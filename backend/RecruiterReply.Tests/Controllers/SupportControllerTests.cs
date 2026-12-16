using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecruiterReply.Controllers;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Extensions;
using RecruiterReply.Models;

namespace RecruiterReply.Tests.Controllers;

// Over HTTP so authorization, the feature flag, reviewer gating and tenant isolation are tested together.
public partial class SupportControllerTests
{
    private static readonly Guid CustomerA = Guid.NewGuid();
    private static readonly Guid CustomerB = Guid.NewGuid();
    private static readonly Guid Reviewer = Guid.NewGuid();

    [Fact]
    public async Task Anonymous_IsRejected_AndFlagOff_Returns404()
    {
        await using (var on = await SupportHost.StartAsync(enabled: true))
            Assert.Equal(HttpStatusCode.Unauthorized, (await on.PostTicketAsync(null, "hello")).StatusCode);
        await using var off = await SupportHost.StartAsync(enabled: false);
        Assert.Equal(HttpStatusCode.NotFound, (await off.PostTicketAsync(CustomerA, "hello")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await off.GetAsync(Reviewer, "/api/support/review")).StatusCode);
    }

    [Fact]
    public async Task Customer_GetsAcknowledgementWithoutDraft_AndSeesOnlyOwnTickets()
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        var created = await host.PostTicketAsync(CustomerA, "Can I unlink my Gmail inbox?");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain("draft", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Google Account", body);
        await host.PostTicketAsync(CustomerB, "I want a refund");

        var mine = await (await host.GetAsync(CustomerA, "/api/support/tickets")).Content.ReadFromJsonAsync<List<SupportTicketResponse>>();
        Assert.Single(mine!);
        Assert.Equal("Can I unlink my Gmail inbox?", mine![0].Message);
        Assert.Equal(SupportTicketStatus.Open, mine[0].Status);
    }

    [Fact]
    public async Task Ticket_StoresDraftForReview_AndSensitiveRequestsEscalate()
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        await host.PostTicketAsync(CustomerA, "Can I unlink my Gmail inbox?");
        await host.PostTicketAsync(CustomerB, "Please refund my last payment");
        var tickets = await host.TicketsAsync();
        var gmail = tickets.Single(t => t.UserId == CustomerA);
        Assert.Equal(("draft", "gmail"), (gmail.Outcome, gmail.ArticleId));
        var refund = tickets.Single(t => t.UserId == CustomerB);
        Assert.Equal(("escalate", "billing", "human-only-policy"), (refund.Outcome, refund.ArticleId, refund.Reason));
        Assert.All(tickets, t => Assert.True(t.ExpiresAt > t.CreatedAt.AddDays(89)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyMessage_IsRejected(string message)
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostTicketAsync(CustomerA, message)).StatusCode);
    }

    [Fact]
    public async Task OversizedMessage_IsRejected()
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostTicketAsync(CustomerA, new string('x', SupportController.MaxMessageLength + 1))).StatusCode);
    }

    [Fact]
    public async Task OpenTicketCap_IsEnforcedPerUser()
    {
        await using var host = await SupportHost.StartAsync(enabled: true, maxOpen: 2);
        Assert.Equal(HttpStatusCode.Created, (await host.PostTicketAsync(CustomerA, "one")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await host.PostTicketAsync(CustomerA, "two")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.PostTicketAsync(CustomerA, "three")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await host.PostTicketAsync(CustomerB, "one")).StatusCode);
    }

    [Fact]
    public async Task ReviewRoutes_Return404ForNonReviewers()
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        await host.PostTicketAsync(CustomerA, "hello");
        var id = (await host.TicketsAsync()).Single().Id;
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync(CustomerA, "/api/support/review")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync(CustomerA, "/api/support/review/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.PostReviewAsync(CustomerA, id, new SupportReviewRequest { Verdict = "correct", Resolve = true })).StatusCode);
        Assert.Null((await host.TicketsAsync()).Single().ReviewVerdict);
    }

    [Fact]
    public async Task Reviewer_SeesQueueWithEmail_RecordsVerdict_AndGetsMetrics()
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        await host.PostTicketAsync(CustomerA, "Can I unlink my Gmail inbox?");
        await host.PostTicketAsync(CustomerB, "I want a refund");

        var queue = await (await host.GetAsync(Reviewer, "/api/support/review")).Content.ReadFromJsonAsync<List<SupportReviewItem>>();
        Assert.Equal(2, queue!.Count);
        var gmail = queue.Single(q => q.UserId == CustomerA);
        Assert.Equal("a@example.invalid", gmail.CustomerEmail);
        Assert.NotEmpty(gmail.Sources);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostReviewAsync(Reviewer, gmail.Id, new SupportReviewRequest { Verdict = "great" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.PostReviewAsync(Reviewer, Guid.NewGuid(), new SupportReviewRequest { Verdict = "correct" })).StatusCode);
        var reviewed = await (await host.PostReviewAsync(Reviewer, gmail.Id, new SupportReviewRequest { Verdict = "correct", Resolve = true }))
            .Content.ReadFromJsonAsync<SupportReviewItem>();
        Assert.Equal(("correct", SupportTicketStatus.Resolved), (reviewed!.ReviewVerdict, reviewed.Status));
        Assert.NotNull(reviewed.ResolvedAt);

        var mine = await (await host.GetAsync(CustomerA, "/api/support/tickets")).Content.ReadFromJsonAsync<List<SupportTicketResponse>>();
        Assert.Equal(SupportTicketStatus.Resolved, mine!.Single().Status);

        var metrics = await (await host.GetAsync(Reviewer, "/api/support/review/metrics")).Content.ReadFromJsonAsync<SupportReviewMetrics>();
        Assert.Equal((2, 1, 1, 0.5, 1, 1.0), (metrics!.Tickets, metrics.Open, metrics.Escalated, metrics.EscalationRate, metrics.Reviewed, metrics.DraftAccuracy!.Value));
    }

    [Fact]
    public async Task ExpiredTickets_ArePurgedAndHidden()
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        await host.WithDbAsync(db =>
        {
            db.SupportTickets.Add(new SupportTicketEntity
            {
                Id = Guid.NewGuid(), UserId = CustomerA, Message = "old", Outcome = "escalate", Reason = "x", Category = "unknown",
                DraftText = "x", KnowledgeVersion = "v", CreatedAt = DateTime.UtcNow.AddDays(-100), ExpiresAt = DateTime.UtcNow.AddDays(-10),
            });
            return db.SaveChangesAsync();
        });
        Assert.Empty((await (await host.GetAsync(CustomerA, "/api/support/tickets")).Content.ReadFromJsonAsync<List<SupportTicketResponse>>())!);
        await host.PostTicketAsync(CustomerA, "new");
        Assert.Single(await host.TicketsAsync());
    }

    private sealed class SupportHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private SupportHost(WebApplication app)
        {
            _app = app;
            _client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        }

        public static async Task<SupportHost> StartAsync(bool enabled, int maxOpen = 5, TimeProvider? time = null, string? reviewerIds = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SupportAgent:Enabled"] = enabled.ToString(),
                ["SupportAgent:ReviewerUserIds"] = reviewerIds ?? Reviewer.ToString(),
                ["SupportAgent:MaxOpenTicketsPerUser"] = maxOpen.ToString(),
            });
            var databaseName = Guid.NewGuid().ToString();
            builder.Services.AddDbContext<RecruiterReplyDbContext>(o => o.UseInMemoryDatabase(databaseName));
            builder.Services.AddSingleton<TimeProvider>(time ?? TimeProvider.System);
            builder.Services.AddSupportAgent(builder.Configuration);
            builder.Services.AddRateLimiter(o => o.AddPolicy("support-tickets", _ =>
                System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("test")));
            builder.Services.AddControllers().AddApplicationPart(typeof(SupportController).Assembly);
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
            builder.Services.AddAuthorization();

            var app = builder.Build();
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RecruiterReplyDbContext>();
                db.Users.AddRange(
                    new UserEntity { Id = CustomerA, Email = "a@example.invalid" },
                    new UserEntity { Id = CustomerB, Email = "b@example.invalid" },
                    new UserEntity { Id = Reviewer, Email = "owner@example.invalid" });
                await db.SaveChangesAsync();
            }

            await app.StartAsync();
            return new SupportHost(app);
        }

        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid? userId, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (userId is not null) request.Headers.Add(TestAuthHandler.UserHeader, userId.ToString());
            if (body is not null) request.Content = JsonContent.Create(body);
            return await _client.SendAsync(request);
        }

        public Task<HttpResponseMessage> PostTicketAsync(Guid? userId, string message) =>
            SendAsync(HttpMethod.Post, "/api/support/tickets", userId, new CreateSupportTicketRequest { Message = message });

        public Task<HttpResponseMessage> PostReviewAsync(Guid? userId, Guid id, SupportReviewRequest body) =>
            SendAsync(HttpMethod.Post, $"/api/support/review/{id}", userId, body);

        public Task<HttpResponseMessage> PostRawTicketAsync(Guid userId, object body) =>
            SendAsync(HttpMethod.Post, "/api/support/tickets", userId, body);

        public Task<HttpResponseMessage> GetAsync(Guid? userId, string path) => SendAsync(HttpMethod.Get, path, userId);

        public Task<List<SupportTicketEntity>> TicketsAsync() => WithDbAsync(db => db.SupportTickets.AsNoTracking().ToListAsync());

        public async Task<T> WithDbAsync<T>(Func<RecruiterReplyDbContext, Task<T>> action)
        {
            using var scope = _app.Services.CreateScope();
            return await action(scope.ServiceProvider.GetRequiredService<RecruiterReplyDbContext>());
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string UserHeader = "X-Test-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var userId = Request.Headers[UserHeader].ToString();
            if (userId.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
