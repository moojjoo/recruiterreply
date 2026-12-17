using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RecruiterReply.Services;

namespace RecruiterReply.Tests.Services;

public class PublicReleaseCatalogTests
{
    private sealed class Handler(string response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(response) });
        }
    }

    private static PublicReleaseCatalog Catalog(Handler handler)
    {
        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(c => c.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, false));
        return new PublicReleaseCatalog(clients.Object, NullLogger<PublicReleaseCatalog>.Instance);
    }

    [Fact]
    public async Task OnlyPublishedMatchingBuildsAreCached()
    {
        var sha = new string('a', 40);
        var digest = "sha256:" + new string('1', 64);
        var release = new { tag_name = "v1.0.0", target_commitish = sha, draft = false, prerelease = false,
            published_at = "2026-12-17", body = $"<!-- rr-build {sha} 123 {digest} -->\nNotes" };
        var handler = new Handler(JsonSerializer.Serialize(new[] { release, release with { draft = true },
            release with { prerelease = true }, release with { target_commitish = "main" },
            release with { tag_name = "latest" }, release with { body = "no marker" } }));
        var catalog = Catalog(handler);
        var builds = await catalog.GetAsync(default);
        Assert.Equal(new PublicReleaseCatalog.PublishedBuild("v1.0.0", sha, "123", digest), Assert.Single(builds!));
        Assert.Same(builds, await catalog.GetAsync(default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task InvalidCatalogIsUnavailable()
    {
        Assert.Null(await Catalog(new Handler("invalid")).GetAsync(default));
    }
}
