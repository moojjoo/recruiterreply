using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RecruiterReply.Services;

// Only the server contacts GitHub. Never forward browser headers or return release prose.
public sealed class PublicReleaseCatalog(IHttpClientFactory clients, ILogger<PublicReleaseCatalog> logger)
{
    private readonly SemaphoreSlim refresh = new(1);
    private DateTimeOffset expires;
    private List<PublishedBuild>? cached;

    public async Task<List<PublishedBuild>?> GetAsync(CancellationToken cancellationToken)
    {
        await refresh.WaitAsync(cancellationToken);
        try
        {
            if (DateTimeOffset.UtcNow < expires) return cached;
            using var client = clients.CreateClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RecruiterReply/1.0");
            client.MaxResponseContentBufferSize = 4_000_000;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var builds = new List<PublishedBuild>();
            for (var page = 1; ; page++)
            {
                var url = $"https://api.github.com/repos/moojjoo/recruiterreply/releases?per_page=100&page={page}";
                var json = await client.GetStringAsync(url, timeout.Token);
                var releases = JsonSerializer.Deserialize<Release[]>(json) ?? throw new JsonException();
                foreach (var release in releases)
                {
                    if (release.Published is null || release.Draft || release.Prerelease ||
                        !Regex.IsMatch(release.Tag ?? "", @"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z")) continue;
                    var marker = Regex.Match(release.Body ?? "",
                        @"\A<!-- rr-build ([a-f0-9]{40}) ([0-9]+) (sha256:[a-f0-9]{64}) -->");
                    if (marker.Success && marker.Groups[1].Value == release.Target)
                        builds.Add(new(release.Tag!, release.Target!, marker.Groups[2].Value, marker.Groups[3].Value));
                }
                if (releases.Length < 100) break;
            }
            expires = DateTimeOffset.UtcNow.AddMinutes(10);
            return cached = builds;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException)
        {
            logger.LogWarning("Public release metadata unavailable");
            expires = DateTimeOffset.UtcNow.AddMinutes(2);
            return cached = null;
        }
        finally { refresh.Release(); }
    }

    public record PublishedBuild(string Version, string Sha, string Run, string Digest);

    private record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("target_commitish")] string? Target,
        [property: JsonPropertyName("published_at")] string? Published,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease,
        [property: JsonPropertyName("body")] string? Body);
}
