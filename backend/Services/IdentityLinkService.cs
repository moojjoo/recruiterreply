using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RecruiterReply.Data;
using RecruiterReply.Entities;

namespace RecruiterReply.Services;

// A verified identity waiting for the signed-in user to confirm it (#712). It lives only in a
// short-lived, encrypted, HttpOnly cookie, so cancelling or letting it expire changes nothing.
public sealed record PendingIdentityLink(
    Guid UserId,
    string SessionBinding,
    string Subject,
    string Email,
    string Method,
    bool ReplaceExisting,
    string BindingFingerprint,
    DateTimeOffset ExpiresAt);

public sealed record PendingIdentityLinkView(string Method, string MaskedEmail, bool ReplacesExisting, DateTimeOffset ExpiresAt);

public sealed record LinkedIdentityView(string? Method, string MaskedEmail, DateTime LinkedAt, bool CurrentSession);

public enum IdentityLinkOutcome { Linked, Replaced, ReplacedCurrentSession }

public sealed class IdentityLinkException(string message) : InvalidOperationException(message);

public interface IIdentityLinkService
{
    string Protect(PendingIdentityLink link);
    PendingIdentityLink? Unprotect(string? value, DateTimeOffset now);
    Task<string> GetBindingFingerprintAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IdentityLinkOutcome> CommitAsync(PendingIdentityLink link, string currentSubject, DateTimeOffset now,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LinkedIdentityView>> ListAsync(Guid userId, string? currentSubject,
        CancellationToken cancellationToken = default);
}

public sealed class IdentityLinkService : IIdentityLinkService
{
    public const string PendingCookieName = "__Host-rr_link_pending";
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(5);
    private const string Provider = "cognito";
    private readonly RecruiterReplyDbContext _db;
    private readonly IDataProtector _protector;
    private readonly ILogger<IdentityLinkService> _logger;

    public IdentityLinkService(RecruiterReplyDbContext db, IDataProtectionProvider dataProtection,
        ILogger<IdentityLinkService> logger)
    {
        _db = db;
        _protector = dataProtection.CreateProtector("recruiterreply-identity-link-pending-v1");
        _logger = logger;
    }

    public string Protect(PendingIdentityLink link) => _protector.Protect(JsonSerializer.Serialize(link));

    public PendingIdentityLink? Unprotect(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var link = JsonSerializer.Deserialize<PendingIdentityLink>(_protector.Unprotect(value));
            return link is not null && link.ExpiresAt > now && IdentityMethods.IsKnown(link.Method) ? link : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    public async Task<string> GetBindingFingerprintAsync(Guid userId, CancellationToken cancellationToken = default)
        => Fingerprint(await ActiveIdentities(userId).AsNoTracking().ToListAsync(cancellationToken));

    public async Task<IdentityLinkOutcome> CommitAsync(PendingIdentityLink link, string currentSubject,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        // Serializable plus the unique indexes make concurrent claims and replacements fail
        // closed. A failed commit leaves no partial association.
        await using var transaction = _db.Database.IsRelational()
            ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        try
        {
            var user = await _db.Users.SingleOrDefaultAsync(candidate =>
                candidate.Id == link.UserId && candidate.IsActive, cancellationToken)
                ?? throw new IdentityLinkException("The account to link is unavailable.");
            var active = await ActiveIdentities(user.Id).ToListAsync(cancellationToken);
            if (!FixedTimeEquals(Fingerprint(active), link.BindingFingerprint))
                throw new IdentityLinkException("The account's sign-in methods changed during linking.");
            if (active.Any(identity => identity.Method is null))
                throw new IdentityLinkException("Sign in again before adding a sign-in method.");

            if (await _db.UserIdentities.AnyAsync(candidate =>
                    candidate.Provider == Provider && candidate.Subject == link.Subject, cancellationToken))
                throw new IdentityLinkException("This identity is already linked or was replaced.");
            if (await _db.Users.AnyAsync(candidate => candidate.Id != user.Id && candidate.AuthProvider == Provider
                    && candidate.ProviderUserId == link.Subject, cancellationToken))
                throw new IdentityLinkException("This identity belongs to another account.");

            var displaced = active.Where(identity => identity.Method == link.Method).ToList();
            if (displaced.Count > 0 && !link.ReplaceExisting)
                throw new IdentityLinkException("A sign-in method of this kind is already linked.");
            foreach (var identity in displaced)
            {
                identity.RevokedAt = now.UtcDateTime;
                if (user.AuthProvider == Provider && user.ProviderUserId == identity.Subject)
                    user.ProviderUserId = link.Subject;
            }
            user.UpdatedAt = now.UtcDateTime;
            // Revocations are saved first so the one-active-method index never sees two rows.
            await _db.SaveChangesAsync(cancellationToken);

            _db.UserIdentities.Add(new UserIdentityEntity
            {
                Id = Guid.NewGuid(), UserId = user.Id, Provider = Provider, Subject = link.Subject,
                Email = link.Email, Method = link.Method,
                CreatedAt = now.UtcDateTime, LastUsedAt = now.UtcDateTime
            });
            await _db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);

            var outcome = displaced.Count == 0 ? IdentityLinkOutcome.Linked
                : displaced.Any(identity => identity.Subject == currentSubject) ? IdentityLinkOutcome.ReplacedCurrentSession
                : IdentityLinkOutcome.Replaced;
            _logger.LogInformation(
                "Identity link committed for user {UserId}: method {Method}, outcome {Outcome}, new identity {NewIdentity}, displaced {Displaced}",
                user.Id, link.Method, outcome, IdentityFingerprint(link.Subject),
                string.Join(',', displaced.Select(identity => IdentityFingerprint(identity.Subject))));
            return outcome;
        }
        catch (Exception ex) when (ex is not IdentityLinkException && IsLostRace(ex))
        {
            _logger.LogWarning(ex, "Identity link for user {UserId} lost a concurrent claim", link.UserId);
            throw new IdentityLinkException("The identity could not be linked.");
        }
    }

    // Unique-index violations and serialization failures, however EF wraps them, mean another
    // writer won. They fail closed; nothing from this attempt was committed.
    private static bool IsLostRace(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is DbUpdateException) return true;
            if (current is Npgsql.PostgresException { SqlState: "40001" or "23505" }) return true;
        }
        return false;
    }

    public async Task<IReadOnlyList<LinkedIdentityView>> ListAsync(Guid userId, string? currentSubject,
        CancellationToken cancellationToken = default)
        => (await ActiveIdentities(userId).AsNoTracking().OrderBy(identity => identity.CreatedAt)
                .ToListAsync(cancellationToken))
            .Select(identity => new LinkedIdentityView(identity.Method, MaskEmail(identity.Email), identity.CreatedAt,
                identity.Subject == currentSubject))
            .ToList();

    public static string SessionBinding(string sessionId)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("rr-link-session:" + sessionId)));

    public static bool FixedTimeEquals(string? left, string? right)
        => left is not null && right is not null
           && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));

    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        return $"{email[0]}***{email[at..]}";
    }

    public static string IdentityFingerprint(string subject)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)))[..16];

    private IQueryable<UserIdentityEntity> ActiveIdentities(Guid userId)
        => _db.UserIdentities.Where(identity =>
            identity.UserId == userId && identity.Provider == Provider && identity.RevokedAt == null);

    private static string Fingerprint(IEnumerable<UserIdentityEntity> identities)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', identities
            .OrderBy(identity => identity.Id)
            .Select(identity => $"{identity.Id:N}|{identity.Method}|{identity.Subject}")))));
}
