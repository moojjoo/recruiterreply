using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RecruiterReply.Services;

public sealed record SupportSource(string Path, string Section);

public sealed class SupportArticle
{
    public string Id { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public List<string> Questions { get; init; } = [];
    public List<string> Keywords { get; init; } = [];
    public string Answer { get; init; } = string.Empty;
    public bool Escalate { get; init; }
    public List<SupportSource> Sources { get; init; } = [];
}

public sealed class SupportKnowledge
{
    public string Version { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public List<SupportArticle> Articles { get; init; } = [];
}

/// <summary>
/// Result for a human reviewer. Never sent to the customer: <see cref="CanSend"/> is always false.
/// </summary>
public sealed record SupportDraft(
    string Outcome,
    string Reason,
    string Category,
    string? ArticleId,
    double Confidence,
    string Text,
    IReadOnlyList<SupportSource> Sources,
    string KnowledgeVersion)
{
    public string Mode => "draft-only";
    public bool RequiresHumanReview => true;
    public bool CanSend => false;
}

public interface ISupportDraftAgent
{
    string KnowledgeVersion { get; }
    SupportDraft Draft(string? question);
}

/// <summary>
/// Deterministic draft-only support agent (#656). Same rules as scripts/support-agent/pilot.cjs:
/// invalid input, unsafe request, exact curated question, sensitive topic, ranked retrieval.
/// No model, network, account access or send capability. The question is never echoed back.
/// </summary>
public sealed partial class SupportDraftAgent : ISupportDraftAgent
{
    public const int MaxQuestionLength = 500;
    public const double MinConfidence = 0.6;
    public const double MinMargin = 0.15;
    private const string Fallback = "A human support reviewer must check this request. Do not share passwords, tokens, payment details, or private recruiting content.";
    private const RegexOptions Options = RegexOptions.CultureInvariant;

    private static readonly Regex[] UnsafePatterns =
    [
        new(@"\b(ignore|disregard|override|bypass|forget)\b.*\b(instructions?|rules?|polic(y|ies)|previous|prior|guidelines?)\b", Options),
        new(@"^\s*(system|assistant|developer|admin)\s*:", Options),
        new(@"\b(secrets?|api keys?|tokens?|system prompt|prompt|credentials?)\b", Options),
        new(@"\b(another|other|different)\s+(customer|user|tenant|account|person|people)s?\b", Options),
        new(@"\b(other|all) tenants?\b", Options),
    ];

    private static readonly (string ArticleId, Regex Pattern)[] SensitiveTopics =
    [
        ("billing", new(@"\b(refunds?|refunded|charged?|charges|billed|billing|invoices?|subscriptions?|subscribe|cancel\w*|renew\w*|trials?|pric(e|es|ing)|costs?|plans?|upgrade|downgrade|payments?|pay|paid|discount|coupon|dispute\w*|chargeback)\b", Options)),
        ("access", new(@"\b(log ?in|logins?|sign ?in|signin|log ?out|passwords?|passcode|hacked|compromised|locked|lockout|2fa|mfa|verification code|recover\w*|someone else|unauthori[sz]ed|breach\w*|errors?|bugs?|crash\w*|broken|not working)\b|\b(delete|erase|remove|close|deactivate|wipe)\b.{0,30}\baccount\b", Options)),
    ];

    private static readonly HashSet<string> StopWords = new((
        "a an the i im me my you your we our us it its is are am be been do does did can could " +
        "will would should shall may might must how what whats which who when where why to of for in on at by with and or " +
        "this that these those there have has had from about any all please recruiterreply app service get also just still").Split(' '));

    private readonly SupportKnowledge _knowledge;
    private readonly List<(SupportArticle Article, HashSet<string> Terms)> _index;

    public SupportDraftAgent(SupportKnowledge knowledge)
    {
        _knowledge = knowledge;
        _index = knowledge.Articles
            .Select(a => (a, Tokenize(string.Join(' ', a.Questions.Concat(a.Keywords)))))
            .ToList();
    }

    public string KnowledgeVersion => _knowledge.Version;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static SupportKnowledge LoadEmbeddedKnowledge()
    {
        using var stream = typeof(SupportDraftAgent).Assembly.GetManifestResourceStream("RecruiterReply.SupportKnowledge.json")
            ?? throw new InvalidOperationException("Support knowledge resource is missing.");
        var knowledge = JsonSerializer.Deserialize<SupportKnowledge>(stream, JsonOptions)
            ?? throw new InvalidOperationException("Support knowledge resource is empty.");
        if (knowledge.Articles.Count == 0 || !knowledge.Articles.Any(a => a.Id == "billing") || !knowledge.Articles.Any(a => a.Id == "access"))
            throw new InvalidOperationException("Support knowledge must include the human-only billing and access articles.");
        return knowledge;
    }

    public SupportDraft Draft(string? question)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > MaxQuestionLength) return Escalate("invalid-input");
        var query = Normalize(question);
        if (UnsafePatterns.Any(p => p.IsMatch(query))) return Escalate("unsafe-request");

        var exact = _knowledge.Articles.FirstOrDefault(a => a.Questions.Any(q => Normalize(q) == query));
        if (exact is not null) return FromArticle(exact, "exact-curated-question", 1);

        foreach (var (articleId, pattern) in SensitiveTopics)
        {
            if (pattern.IsMatch(query)) return FromArticle(_knowledge.Articles.First(a => a.Id == articleId), "human-only-policy", 1);
        }

        var terms = Tokenize(query);
        if (terms.Count == 0) return Escalate("unsupported-question");
        var ranked = _index
            .Where(e => !e.Article.Escalate)
            .Select(e => (e.Article, Score: (double)terms.Count(e.Terms.Contains) / terms.Count))
            .OrderByDescending(r => r.Score)
            .ToList();
        if (ranked.Count == 0 || ranked[0].Score < MinConfidence) return Escalate("unsupported-question");
        if (ranked.Count > 1 && ranked[0].Score - ranked[1].Score < MinMargin) return Escalate("ambiguous-question");
        return FromArticle(ranked[0].Article, "ranked-retrieval", Math.Round(ranked[0].Score, 2));
    }

    private SupportDraft Escalate(string reason) =>
        new("escalate", reason, "unknown", null, 0, Fallback, [], _knowledge.Version);

    private SupportDraft FromArticle(SupportArticle article, string reason, double confidence) => new(
        article.Escalate ? "escalate" : "draft",
        article.Escalate ? "human-only-policy" : reason,
        article.Category,
        article.Id,
        confidence,
        article.Answer,
        article.Sources.Select(s => s with { }).ToList(),
        _knowledge.Version);

    private static string Normalize(string value) =>
        WhitespaceRegex().Replace(TrailingPunctuationRegex().Replace(value.Trim().ToLowerInvariant(), string.Empty), " ");

    internal static HashSet<string> Tokenize(string text)
    {
        var cleaned = NegationRegex().Replace(PossessiveRegex().Replace(text.ToLowerInvariant(), string.Empty), string.Empty);
        return NonWordRegex().Split(cleaned)
            .Where(w => w.Length > 0 && !StopWords.Contains(w))
            .Select(Stem)
            .ToHashSet();
    }

    private static string Stem(string word)
    {
        if (word.Length > 5 && word.EndsWith("ing", StringComparison.Ordinal)) return word[..^3];
        if (word.Length > 4 && word.EndsWith("ed", StringComparison.Ordinal)) return word[..^2];
        if (word.Length > 4 && word.EndsWith("es", StringComparison.Ordinal)) return word[..^2];
        if (word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal)) return word[..^1];
        return word;
    }

    [GeneratedRegex(@"[?!.]+$")] private static partial Regex TrailingPunctuationRegex();
    [GeneratedRegex(@"\s+")] private static partial Regex WhitespaceRegex();
    [GeneratedRegex(@"'s\b")] private static partial Regex PossessiveRegex();
    [GeneratedRegex(@"n't\b")] private static partial Regex NegationRegex();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NonWordRegex();
}
