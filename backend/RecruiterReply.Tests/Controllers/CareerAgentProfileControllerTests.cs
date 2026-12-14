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
using RecruiterReply.Repositories;

namespace RecruiterReply.Tests.Controllers;

// Goes over HTTP so authorization, the feature flag and model binding are tested together.
// All people and employers are fictional.
public class CareerAgentProfileControllerTests
{
    private const string Route = "/api/career-agent/profile";
    private static readonly Guid PilotA = Guid.NewGuid();
    private static readonly Guid PilotB = Guid.NewGuid();
    private static readonly Guid PaidUser = Guid.NewGuid();

    private static SaveCareerAgentProfileRequest ValidRequest() => new()
    {
        AcceptedConsentVersion = CareerAgentConsent.CurrentVersion,
        ContactEmail = " candidate@example.invalid ",
        ContactPhone = "555-0100",
        ContactConfirmed = true,
        Employment = [new() { Employer = "Example Harbor", Title = "Analyst", Start = "2020-01", Current = true }],
        Qualifications = [new() { Name = "Example skill", Evidence = "Example project", Confirmed = true }],
    };

    [Fact]
    public async Task AnonymousCallers_AreRejectedWhetherTheFlagIsOnOrOff()
    {
        foreach (var enabled in new[] { true, false })
        {
            await using var host = await CareerAgentHost.StartAsync(enabled);
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete })
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(method, null, ValidRequest())).StatusCode);
            }
        }
    }

    [Fact]
    public async Task WithoutConfiguration_EveryActionIsNotFoundAndNothingIsStored()
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: null);
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(method, PilotA, ValidRequest())).StatusCode);
        }

        Assert.Empty(await host.ProfilesAsync());
    }

    [Fact]
    public async Task UserWithoutEntitlement_CannotSaveButCanReadAndDeleteTheirOwnData()
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Put, PaidUser, ValidRequest())).StatusCode);
        Assert.Empty(await host.ProfilesAsync());

        // A profile saved while the user was still in the pilot.
        await host.AddProfileAsync(PaidUser);
        var response = await host.GetAsync(PaidUser);
        Assert.False(response.Entitled);
        Assert.NotNull(response.Profile);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, PaidUser)).StatusCode);
        Assert.Empty(await host.ProfilesAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CareerAgentConsent.CurrentVersion - 1)]
    [InlineData(CareerAgentConsent.CurrentVersion + 1)]
    public async Task WithoutCurrentConsent_NothingIsStored(int? version)
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);
        var request = ValidRequest();
        request.AcceptedConsentVersion = version;

        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Put, PilotA, request)).StatusCode);
        Assert.Empty(await host.ProfilesAsync());
    }

    [Fact]
    public async Task SavedProfile_IsReturnedWithItsConsent()
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);
        Assert.Null((await host.GetAsync(PilotA)).Profile);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, PilotA, ValidRequest())).StatusCode);

        var response = await host.GetAsync(PilotA);
        Assert.True(response.Entitled);
        Assert.Equal(CareerAgentConsent.CurrentVersion, response.Profile!.ConsentVersion);
        Assert.NotEqual(default, response.Profile.ConsentedAt);
        Assert.Equal("candidate@example.invalid", response.Profile.ContactEmail);
        Assert.Equal("Example Harbor", Assert.Single(response.Profile.Employment).Employer);
        Assert.Equal("Example project", Assert.Single(response.Profile.Qualifications).Evidence);
        Assert.Empty(response.Profile.Findings);
    }

    [Fact]
    public async Task UnfinishedProfile_IsSavedWithFindings()
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);
        var request = ValidRequest();
        request.ContactConfirmed = false;
        request.Employment = [new() { Employer = "Example Harbor", Title = "Analyst", Start = "2024-05", End = "2021-01" }];
        request.Qualifications[0].Confirmed = false;

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, PilotA, request)).StatusCode);

        Assert.Equal(
            [CareerAgentFindingCodes.ContactReview, CareerAgentFindingCodes.EmploymentDates, CareerAgentFindingCodes.ClaimEvidence],
            (await host.GetAsync(PilotA)).Profile!.Findings.Select(f => f.Code));
    }

    [Fact]
    public async Task ContactConfirmation_LastsUntilTheContactChanges()
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);
        await host.SendAsync(HttpMethod.Put, PilotA, ValidRequest());

        var request = ValidRequest();
        request.ContactConfirmed = false;
        await host.SendAsync(HttpMethod.Put, PilotA, request);
        Assert.NotNull((await host.GetAsync(PilotA)).Profile!.ContactConfirmedAt);

        request.ContactPhone = "555-0101";
        await host.SendAsync(HttpMethod.Put, PilotA, request);
        Assert.Null((await host.GetAsync(PilotA)).Profile!.ContactConfirmedAt);
    }

    [Fact]
    public async Task Users_CannotReadChangeOrDeleteEachOthersProfiles()
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);
        await host.SendAsync(HttpMethod.Put, PilotA, ValidRequest());

        Assert.Null((await host.GetAsync(PilotB)).Profile);

        var request = ValidRequest();
        request.ContactEmail = "other@example.invalid";
        await host.SendAsync(HttpMethod.Put, PilotB, request);
        Assert.Equal("candidate@example.invalid", (await host.GetAsync(PilotA)).Profile!.ContactEmail);

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, PilotB)).StatusCode);
        Assert.Equal(PilotA, Assert.Single(await host.ProfilesAsync()).UserId);
    }

    [Fact]
    public async Task Delete_RemovesOnlyCareerAgentDataAndCanBeRepeated()
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);
        await host.SendAsync(HttpMethod.Put, PilotA, ValidRequest());
        await host.AddPreferencesAsync(PilotA);

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, PilotA)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, PilotA)).StatusCode);

        Assert.Null((await host.GetAsync(PilotA)).Profile);
        Assert.True(await host.HasPreferencesAsync(PilotA));
    }

    public static TheoryData<string, Action<SaveCareerAgentProfileRequest>> UnstorableRequests => new()
    {
        { "malformed email", r => r.ContactEmail = "not an email" },
        { "display-name email", r => r.ContactEmail = "Example <candidate@example.invalid>" },
        { "long phone", r => r.ContactPhone = new string('5', 41) },
        { "too many roles", r => r.Employment = [.. Enumerable.Range(0, 51).Select(_ => new CareerAgentEmployment())] },
        { "null role", r => r.Employment = [null!] },
        { "null list", r => r.Qualifications = null! },
        { "long employer", r => r.Employment[0].Employer = new string('a', 201) },
        { "long date", r => r.Employment[0].End = "2024-01-01T00:00" },
        { "long evidence", r => r.Qualifications[0].Evidence = new string('a', 1001) },
    };

    [Theory]
    [MemberData(nameof(UnstorableRequests), DisableDiscoveryEnumeration = true)]
    public async Task UnstorableRequest_IsRejected(string reason, Action<SaveCareerAgentProfileRequest> change)
    {
        await using var host = await CareerAgentHost.StartAsync(enabled: true);
        var request = ValidRequest();
        change(request);

        var response = await host.SendAsync(HttpMethod.Put, PilotA, request);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{reason}: {response.StatusCode}");
        Assert.Empty(await host.ProfilesAsync());
    }

    private sealed class CareerAgentHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private CareerAgentHost(WebApplication app)
        {
            _app = app;
            _client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        }

        public static async Task<CareerAgentHost> StartAsync(bool? enabled)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            if (enabled is not null)
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["CareerAgent:Enabled"] = enabled.ToString(),
                    ["CareerAgent:PilotUserIds"] = $"{PilotA},{PilotB}",
                });
            }

            var databaseName = Guid.NewGuid().ToString();
            builder.Services.AddDbContext<RecruiterReplyDbContext>(o => o.UseInMemoryDatabase(databaseName));
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddScoped<IUserRepository, UserRepository>();
            builder.Services.AddCareerAgent(builder.Configuration);
            builder.Services.AddControllers().AddApplicationPart(typeof(CareerAgentProfileController).Assembly);
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
            builder.Services.AddAuthorization();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RecruiterReplyDbContext>();
                db.Users.AddRange(
                    new UserEntity { Id = PilotA, Email = "a@example.invalid" },
                    new UserEntity { Id = PilotB, Email = "b@example.invalid" },
                    new UserEntity { Id = PaidUser, Email = "c@example.invalid", SubscriptionTier = PlanTiers.RecruiterPro });
                await db.SaveChangesAsync();
            }

            await app.StartAsync();
            return new CareerAgentHost(app);
        }

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, Guid? userId, SaveCareerAgentProfileRequest? body = null)
        {
            using var request = new HttpRequestMessage(method, Route);
            if (userId is not null) request.Headers.Add(TestAuthHandler.UserHeader, userId.ToString());
            if (method == HttpMethod.Put) request.Content = JsonContent.Create(body);
            return await _client.SendAsync(request);
        }

        public async Task<CareerAgentProfileResponse> GetAsync(Guid userId)
        {
            var response = await SendAsync(HttpMethod.Get, userId);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<CareerAgentProfileResponse>())!;
        }

        public Task<List<CareerAgentProfileEntity>> ProfilesAsync() =>
            WithDbAsync(db => db.CareerAgentProfiles.ToListAsync());

        public Task AddProfileAsync(Guid userId) => WithDbAsync(db =>
        {
            db.CareerAgentProfiles.Add(new CareerAgentProfileEntity { Id = Guid.NewGuid(), UserId = userId, ConsentVersion = 1 });
            return db.SaveChangesAsync();
        });

        public Task AddPreferencesAsync(Guid userId) => WithDbAsync(db =>
        {
            db.CareerProfiles.Add(new CareerProfileEntity { Id = Guid.NewGuid(), UserId = userId });
            return db.SaveChangesAsync();
        });

        public Task<bool> HasPreferencesAsync(Guid userId) =>
            WithDbAsync(db => db.CareerProfiles.AnyAsync(p => p.UserId == userId));

        private async Task<T> WithDbAsync<T>(Func<RecruiterReplyDbContext, Task<T>> action)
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
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
