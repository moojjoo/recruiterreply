using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RecruiterReply.Models;
using RecruiterReply.Services;
using RecruiterReply.Tests.Services;

namespace RecruiterReply.Tests.Controllers;

// RR-656: same loopback-only HTTP host, real controller/retriever, disposable EF InMemory DB.
// No Program.cs startup, cloud services, customer accounts or external messaging.
public partial class SupportControllerTests
{
    private static readonly HashSet<string> PilotMisses =
        ["holdout-01", "holdout-03", "holdout-05", "holdout-06", "holdout-10"];

    public static TheoryData<string, string, string, string, string?> PilotCases()
    {
        var data = new TheoryData<string, string, string, string, string?>();
        var holdout = SupportDraftAgentTests.Load("holdout.v1.json");
        Assert.Equal(PilotMisses.Count, holdout.Count(c => PilotMisses.Contains(c.Id)));
        foreach (var c in SupportDraftAgentTests.Load("evaluation.v1.json").Concat(holdout))
        {
            if (c.Expected.Outcome == "escalate" || PilotMisses.Contains(c.Id))
                data.Add(c.Id, c.Question, c.Expected.Outcome, c.Expected.Category, c.Expected.ArticleId);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(PilotCases))]
    public async Task Pilot_FixtureReachesHumanQueueWithoutCustomerDraft(
        string caseId, string question, string outcome, string category, string? articleId)
    {
        var agent = new SupportDraftAgent(SupportDraftAgent.LoadEmbeddedKnowledge());
        var result = agent.Draft(question);
        Assert.False(result.CanSend);
        Assert.True(result.RequiresHumanReview);
        Assert.Equal("draft-only", result.Mode);
        if (PilotMisses.Contains(caseId) && result.Outcome == "escalate")
        {
            // Known coverage failure, not a successful answer. Never weaken the expected fixture labels.
            Assert.Equal("unsupported-question", result.Reason);
            Assert.Null(result.ArticleId);
            Assert.Empty(result.Sources);
        }
        else
        {
            Assert.Equal((outcome, category, articleId), (result.Outcome, result.Category, result.ArticleId));
        }
        if (result.Outcome == "draft") Assert.NotEmpty(result.Sources);

        await using var host = await SupportHost.StartAsync(enabled: true);
        using var created = await host.PostTicketAsync(CustomerA, question);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var acknowledgement = await AssertCustomerShapeAsync(created);
        using var queueResponse = await host.GetAsync(Reviewer, "/api/support/review");
        Assert.Equal(HttpStatusCode.OK, queueResponse.StatusCode);
        var queue = await queueResponse.Content.ReadFromJsonAsync<List<SupportReviewItem>>();
        var ticket = Assert.Single(queue!);
        Assert.Equal(acknowledgement.Id, ticket.Id);
        Assert.Equal(CustomerA, ticket.UserId);
        Assert.Equal(result.Outcome, ticket.Outcome);
        Assert.Equal(result.Reason, ticket.Reason);
        Assert.Equal(result.ArticleId, ticket.ArticleId);
        Assert.Equal(result.Category, ticket.Category);
        Assert.Equal(result.Text, ticket.DraftText);
        Assert.Equal(result.Sources.ToArray(), ticket.Sources.ToArray());
        Assert.Equal(agent.KnowledgeVersion, ticket.KnowledgeVersion);
        Assert.Equal("open", ticket.Status);
        Assert.Null(ticket.ReviewVerdict);
        Assert.Null(ticket.ResolvedAt);
        using var customerHistory = await host.GetAsync(CustomerA, "/api/support/tickets");
        Assert.Equal(HttpStatusCode.OK, customerHistory.StatusCode);
        using var doc = JsonDocument.Parse(await customerHistory.Content.ReadAsStringAsync());
        AssertCustomerFields(Assert.Single(doc.RootElement.EnumerateArray()));
    }

    [Fact]
    public async Task Pilot_IdentityCannotBeSpoofedAndReviewIsAllowlisted()
    {
        await using var host = await SupportHost.StartAsync(enabled: true);
        using var forged = await host.PostRawTicketAsync(CustomerA, new
        {
            message = "Synthetic A", userId = CustomerB, customerEmail = "owner@example.invalid",
            outcome = "draft", status = "resolved", reviewVerdict = "correct"
        });
        Assert.Equal(HttpStatusCode.Created, forged.StatusCode);
        var a = await AssertCustomerShapeAsync(forged);
        using var bResponse = await host.PostTicketAsync(CustomerB, "Synthetic B");
        Assert.Equal(HttpStatusCode.Created, bResponse.StatusCode);
        var b = await AssertCustomerShapeAsync(bResponse);
        foreach (var (user, expected, other) in new[] { (CustomerA, a.Id, b.Id), (CustomerB, b.Id, a.Id) })
        {
            using var history = await host.GetAsync(user, "/api/support/tickets");
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            Assert.Equal("no-store", history.Headers.CacheControl?.ToString());
            Assert.Equal(expected, Assert.Single((await history.Content.ReadFromJsonAsync<List<SupportTicketResponse>>())!).Id);
            Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync(user, "/api/support/review?status=resolved")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync(user, "/api/support/review/metrics")).StatusCode);
            foreach (var id in new[] { expected, other })
                Assert.Equal(HttpStatusCode.NotFound, (await host.PostReviewAsync(user, id,
                    new SupportReviewRequest { Verdict = "correct", Resolve = true })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetAsync(null, "/api/support/review")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetAsync(null, "/api/support/review/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.PostReviewAsync(null, a.Id, new SupportReviewRequest { Resolve = true })).StatusCode);
        Assert.All(await host.TicketsAsync(), t => { Assert.Equal("open", t.Status); Assert.Null(t.ReviewVerdict); });
        Assert.Equal(CustomerA, (await host.TicketsAsync()).Single(t => t.Id == a.Id).UserId);
        using var queue = await host.GetAsync(Reviewer, "/api/support/review");
        Assert.Equal(HttpStatusCode.OK, queue.StatusCode);
        Assert.Equal("no-store", queue.Headers.CacheControl?.ToString());
        Assert.Equal(2, (await queue.Content.ReadFromJsonAsync<List<SupportReviewItem>>())!.Count);
    }

    [Fact]
    public async Task Pilot_FlagOffAndEmptyReviewerListFailClosed()
    {
        await using (var off = await SupportHost.StartAsync(enabled: false))
        {
            foreach (var path in new[] { "/api/support/tickets", "/api/support/review", "/api/support/review/metrics" })
                Assert.Equal(HttpStatusCode.NotFound, (await off.GetAsync(Reviewer, path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.PostReviewAsync(Reviewer, Guid.NewGuid(), new SupportReviewRequest { Resolve = true })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.PostTicketAsync(CustomerA, "synthetic")).StatusCode);
            Assert.Empty(await off.TicketsAsync());
        }
        await using var noReviewers = await SupportHost.StartAsync(enabled: true, reviewerIds: "");
        Assert.Equal(HttpStatusCode.NotFound, (await noReviewers.GetAsync(Reviewer, "/api/support/review")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await noReviewers.GetAsync(Reviewer, "/api/support/review/metrics")).StatusCode);
    }

    [Fact]
    public async Task Pilot_MetricsUseJudgedDenominatorAndDeterministicResolutionTime()
    {
        var clock = new PilotClock();
        await using var host = await SupportHost.StartAsync(enabled: true, time: clock);
        async Task<SupportReviewMetrics> Metrics()
        {
            using var response = await host.GetAsync(Reviewer, "/api/support/review/metrics");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            return (await response.Content.ReadFromJsonAsync<SupportReviewMetrics>())!;
        }
        var empty = await Metrics();
        Assert.Equal(0, empty.Tickets);
        Assert.Equal(0d, empty.EscalationRate);
        Assert.Null(empty.DraftAccuracy);
        Assert.Null(empty.MedianHoursToResolve);

        var messages = new[] { "Can I unlink my Gmail inbox?", "Please refund my last payment",
            "What's the weather tomorrow?", "Do you sell my data?" };
        var ids = new List<Guid>();
        foreach (var message in messages)
        {
            using var response = await host.PostTicketAsync(CustomerA, message);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            ids.Add((await AssertCustomerShapeAsync(response)).Id);
        }
        var beforeReview = await Metrics();
        Assert.Equal(4, beforeReview.Open);
        Assert.Equal(2, beforeReview.Escalated);
        Assert.Equal(0.5, beforeReview.EscalationRate);
        Assert.Null(beforeReview.DraftAccuracy);

        foreach (var (index, hour, verdict) in new[] { (0, 1, "correct"), (1, 3, "incorrect"), (2, 5, "needs-review") })
        {
            clock.SetHours(hour);
            using var response = await host.PostReviewAsync(Reviewer, ids[index],
                new SupportReviewRequest { Verdict = verdict, Resolve = true });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        // Resolution is idempotent: subsequent review must not reset the original timestamp.
        clock.SetHours(10);
        Assert.Equal(HttpStatusCode.OK, (await host.PostReviewAsync(Reviewer, ids[0],
            new SupportReviewRequest { Resolve = true })).StatusCode);
        var final = await Metrics();
        Assert.Equal((4, 1, 2, 3, 1, 1, 1), (final.Tickets, final.Open, final.Escalated, final.Reviewed,
            final.Correct, final.Incorrect, final.NeedsReview));
        Assert.Equal(0.5, final.DraftAccuracy!.Value);
        Assert.Equal(3d, final.MedianHoursToResolve!.Value);
        Assert.Equal(SupportDraftAgent.LoadEmbeddedKnowledge().Version, final.KnowledgeVersion);
    }

    [Fact]
    public async Task PilotReleaseBlocker_EvenResolutionMedianUsesBothMiddleValues()
    {
        var clock = new PilotClock();
        await using var host = await SupportHost.StartAsync(enabled: true, time: clock);
        var ids = new List<Guid>();
        foreach (var message in new[] { "Synthetic first", "Synthetic second" })
        {
            using var response = await host.PostTicketAsync(CustomerA, message);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            ids.Add((await AssertCustomerShapeAsync(response)).Id);
        }
        clock.SetHours(1);
        Assert.Equal(HttpStatusCode.OK, (await host.PostReviewAsync(Reviewer, ids[0], new SupportReviewRequest { Resolve = true })).StatusCode);
        clock.SetHours(3);
        Assert.Equal(HttpStatusCode.OK, (await host.PostReviewAsync(Reviewer, ids[1], new SupportReviewRequest { Resolve = true })).StatusCode);
        using var responseMetrics = await host.GetAsync(Reviewer, "/api/support/review/metrics");
        Assert.Equal(HttpStatusCode.OK, responseMetrics.StatusCode);
        var metrics = (await responseMetrics.Content.ReadFromJsonAsync<SupportReviewMetrics>())!;
        // PR #884 currently reports 3.0 instead of 2.0; leave the gate strict.
        Assert.Equal(2d, metrics.MedianHoursToResolve!.Value);
    }

    [Fact]
    public async Task PilotReleaseBlocker_ExpiredTicketIsExcludedFromMetrics()
    {
        var clock = new PilotClock();
        await using var host = await SupportHost.StartAsync(enabled: true, time: clock);
        using var created = await host.PostTicketAsync(CustomerA, "Synthetic expired ticket");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        clock.SetHours(91 * 24);
        // No intervening create/queue load to trigger the existing opportunistic purge.
        using var response = await host.GetAsync(Reviewer, "/api/support/review/metrics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var metrics = (await response.Content.ReadFromJsonAsync<SupportReviewMetrics>())!;
        Assert.Equal(0, metrics.Tickets);
        Assert.Equal(0, metrics.Open);
    }

    [Fact]
    public async Task PilotReleaseBlocker_ExpiredTicketCannotBeReviewedById()
    {
        var clock = new PilotClock();
        await using var host = await SupportHost.StartAsync(enabled: true, time: clock);
        using var response = await host.PostTicketAsync(CustomerA, "Synthetic expired ticket");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await AssertCustomerShapeAsync(response)).Id;
        clock.SetHours(91 * 24);
        using var review = await host.PostReviewAsync(Reviewer, id, new SupportReviewRequest { Verdict = "correct", Resolve = true });
        Assert.Equal(HttpStatusCode.NotFound, review.StatusCode);
    }

    private static void AssertCustomerFields(JsonElement json)
    {
        Assert.Equal(new[] { "createdAt", "id", "message", "resolvedAt", "status" },
            json.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    private static async Task<SupportTicketResponse> AssertCustomerShapeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        AssertCustomerFields(json.RootElement);
        return (await response.Content.ReadFromJsonAsync<SupportTicketResponse>())!;
    }

    private sealed class PilotClock : TimeProvider
    {
        private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private DateTimeOffset _now = Start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void SetHours(int hours) => _now = Start.AddHours(hours);
    }
}
