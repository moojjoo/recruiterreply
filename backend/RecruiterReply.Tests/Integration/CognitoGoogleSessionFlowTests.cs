using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq;
using RecruiterReply.Authentication;
using RecruiterReply.Controllers;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Middleware;
using RecruiterReply.Models;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;

namespace RecruiterReply.Tests.Integration;

/// <summary>
/// Drives Google sign-in over HTTP through the real controller, BFF service, session
/// authentication, and CSRF middleware. Only the Cognito token endpoint, its signing key,
/// and the session table are synthetic. This is not a live Google sign-in check.
/// </summary>
public sealed class CognitoGoogleSessionFlowTests
{
    private const string SessionCookie = "__Host-rr_session";
    private const string PerimeterCookie = "rr_session";
    private const string Dashboard = "https://dev.example.test/dashboard";
    private const string LoginFailed = "https://dev.example.test/login?error=cognito_auth_failed";

    [Fact]
    public async Task NewGoogleUser_GetsASession_LogsOutOfTheAppOnly_AndReturnsToTheSameAccount()
    {
        await using var host = await AppHost.StartAsync();
        var browser = host.NewBrowser();
        browser.Cookies[PerimeterCookie] = "synthetic-perimeter-session";
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);

        host.SignedInAt = new SyntheticIdentity("google-subject", "new.user@example.test", Google: true);
        Assert.Equal(Dashboard, await browser.SignInAsync("Google"));
        var account = await browser.GetAccountAsync();
        Assert.Equal("new.user@example.test", account.Email);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.LogoutAsync()).StatusCode);
        Assert.False(browser.Cookies.ContainsKey(SessionCookie));
        Assert.Equal("synthetic-perimeter-session", browser.Cookies[PerimeterCookie]);
        Assert.Empty(host.Sessions.Active);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);

        // A later visit, from a browser that holds nothing from the first one.
        var returning = host.NewBrowser();
        Assert.Equal(Dashboard, await returning.SignInAsync("Google"));
        Assert.Equal(account.Id, (await returning.GetAccountAsync()).Id);
        Assert.Equal(1, await host.QueryAsync(db => db.Users.CountAsync()));
        Assert.Equal(1, await host.QueryAsync(db => db.UserIdentities.CountAsync()));
    }

    [Fact]
    public async Task GoogleSignIn_NeverSendsATokenToTheBrowser()
    {
        await using var host = await AppHost.StartAsync();
        var browser = host.NewBrowser();
        host.SignedInAt = new SyntheticIdentity("google-subject", "new.user@example.test", Google: true);

        var landing = await browser.SignInAsync("Google");
        await browser.GetAccountAsync();

        Assert.Empty(new Uri(landing).Query);
        Assert.Empty(new Uri(landing).Fragment);
        Assert.Equal(3, host.IssuedTokens.Count);
        foreach (var token in host.IssuedTokens) Assert.DoesNotContain(token, browser.Transcript);
        Assert.Contains("httponly", browser.SetCookies.Last(cookie => cookie.StartsWith($"{SessionCookie}=")));
    }

    [Fact]
    public async Task GoogleIdentityWithTheEmailOfAnotherAccount_IsRefusedAndChangesNothing()
    {
        await using var host = await AppHost.StartAsync();
        host.SignedInAt = new SyntheticIdentity("native-subject", "shared@example.test");
        var owner = host.NewBrowser();
        Assert.Equal(Dashboard, await owner.SignInAsync());
        var account = await owner.GetAccountAsync();

        host.SignedInAt = new SyntheticIdentity("google-subject", "Shared@Example.test", Google: true);
        var other = host.NewBrowser();
        Assert.Equal(LoginFailed, await other.SignInAsync("Google"));

        Assert.False(other.Cookies.ContainsKey(SessionCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(1, await host.QueryAsync(db => db.Users.CountAsync()));
        Assert.Equal("native-subject", (await host.QueryAsync(db => db.UserIdentities.SingleAsync())).Subject);
        Assert.Equal(account.Id, (await owner.GetAccountAsync()).Id);
    }

    [Fact]
    public async Task EmailSignIn_RemainsAvailableWithoutSelectingAProvider()
    {
        await using var host = await AppHost.StartAsync();
        host.SignedInAt = new SyntheticIdentity("native-subject", "email.user@example.test");
        var browser = host.NewBrowser();

        Assert.Equal(Dashboard, await browser.SignInAsync());

        Assert.Equal("email.user@example.test", (await browser.GetAccountAsync()).Email);
        Assert.False(browser.LastAuthorization!.ContainsKey("identity_provider"));
        Assert.Equal("login", browser.LastAuthorization["prompt"]);
    }

    [Fact]
    public async Task CallbackReplayedInAnotherBrowser_IsRefused()
    {
        await using var host = await AppHost.StartAsync();
        host.SignedInAt = new SyntheticIdentity("google-subject", "new.user@example.test", Google: true);
        var browser = host.NewBrowser();
        await browser.SignInAsync("Google");

        var attacker = host.NewBrowser();
        var replay = await attacker.GetAsync(browser.LastCallback!);

        Assert.Equal(LoginFailed, replay.Headers.Location?.ToString());
        Assert.False(attacker.Cookies.ContainsKey(SessionCookie));
    }

    [Theory]
    [InlineData("/api/auth/google/start")]
    [InlineData("/api/auth/google/callback")]
    [InlineData("/api/auth/google/callback?code=synthetic-code")]
    public async Task LegacyGoogleRoutes_StayRetiredWhenTheBffIsReady_EvenIfLegacyAuthIsEnabled(string path)
    {
        await using var host = await AppHost.StartAsync(legacyAuthEnabled: "true");
        Assert.Equal(HttpStatusCode.Gone, (await host.NewBrowser().GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task LegacyGoogleRoutes_KeepWorkingWhereTheBffIsNotReady()
    {
        // Production today: legacy sign-in is in use and the BFF is not configured.
        await using var host = await AppHost.StartAsync(legacyAuthEnabled: null, bffReady: false);
        var browser = host.NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/auth/google/start")).StatusCode);
        // Google sends this when the person cancels.
        Assert.Equal("https://dev.example.test/login?error=google_auth_failed",
            (await browser.GetAsync("/api/auth/google/callback?error=access_denied")).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await browser.GetAsync("/api/auth/cognito/start?provider=Google")).StatusCode);
    }

    [Fact]
    public async Task DeployedDevConfiguration_RetiresEveryLegacySignInRoute()
    {
        // The value is read from the file that promote.yml deploys. A stale secret cannot undo it.
        await using var host = await AppHost.StartAsync(legacyAuthEnabled: DeployedLegacyAuthSetting("backend-dev"));
        var browser = host.NewBrowser();
        var credentials = new { email = "user@example.test", password = "Synthetic-password-1!", name = "User" };

        Assert.Equal(HttpStatusCode.Gone, (await browser.GetAsync("/api/auth/google/start")).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await browser.GetAsync("/api/auth/google/callback")).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await browser.PostAsync("/api/auth/login", credentials)).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await browser.PostAsync("/api/auth/register", credentials)).StatusCode);
        Assert.Equal(0, await host.QueryAsync(db => db.Users.CountAsync()));
    }

    private static string? DeployedLegacyAuthSetting(string service)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        const string relative = "infra/aws/docker-compose.multi-env.yml";
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, relative))) directory = directory.Parent;
        Assert.NotNull(directory);
        var inService = false;
        foreach (var line in File.ReadLines(Path.Combine(directory.FullName, relative)))
        {
            if (line.StartsWith("  ") && !line.StartsWith("   ")) inService = line.Trim() == $"{service}:";
            else if (inService && line.Trim().StartsWith("LEGACY_AUTH_ENABLED:")) return line.Split(':', 2)[1].Trim().Trim('"');
        }
        return null;
    }

    // Google users carry Cognito's signed "identities" claim, as real federated tokens do (#712).
    private sealed record SyntheticIdentity(string Subject, string Email, bool Google = false);

    private sealed class AppHost : IAsyncDisposable
    {
        private const string Issuer = "https://issuer.example.test";
        private const string ClientId = "application-client";
        private const string ApiResource = "https://api.example.test";
        private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes(
            "synthetic-local-test-signing-key-not-a-real-provider-secret"));
        private readonly WebApplication _app;
        private readonly ConcurrentDictionary<string, string> _nonces = new();
        private Uri _address = new("http://127.0.0.1");

        public InMemorySessions Sessions { get; } = new();
        public List<string> IssuedTokens { get; } = [];
        /// <summary>The account chosen at the synthetic identity provider.</summary>
        public SyntheticIdentity SignedInAt { get; set; } = new("subject", "user@example.test");

        private AppHost(string? legacyAuthEnabled, bool bffReady)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LegacyAuth:Enabled"] = "true",
                ["Frontend:BaseUrl"] = "https://dev.example.test",
                ["Cors:AllowedOrigins:0"] = "https://dev.example.test",
                ["Jwt:Key"] = "synthetic-signing-key-at-least-32-characters",
                ["CognitoBff:Enabled"] = bffReady.ToString(),
                ["CognitoBff:CsrfEnabled"] = "true",
                ["CognitoBff:Issuer"] = Issuer,
                ["CognitoBff:ResourceIdentifier"] = ApiResource,
                ["CognitoBff:ClientId"] = ClientId,
                ["CognitoBff:ClientSecret"] = "synthetic-client-secret",
                ["CognitoBff:Domain"] = "https://application.auth.example.test",
                ["CognitoBff:RedirectUri"] = "https://dev.example.test/api/auth/cognito/callback",
            });
            DeploymentConfigurationOverrides.ApplyLegacyAuth(builder.Configuration, legacyAuthEnabled);

            var services = builder.Services;
            services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly)
                .ConfigureApplicationPartManager(manager => manager.FeatureProviders.Add(new AuthControllerOnly()));
            services.AddAntiforgery(options =>
            {
                options.HeaderName = "X-CSRF-TOKEN";
                options.Cookie.Name = "__Host-rr_csrf";
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            });
            var databaseName = Guid.NewGuid().ToString();
            services.AddDbContext<RecruiterReplyDbContext>(options => options.UseInMemoryDatabase(databaseName));
            services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<IPasswordHashService, PasswordHashService>();
            services.AddScoped<IJwtTokenService, JwtTokenService>();
            var google = new Mock<IGoogleAuthService>();
            google.Setup(service => service.BuildAuthorizationUrl()).Returns("https://accounts.example.test/legacy");
            services.AddSingleton(google.Object);
            services.AddSingleton<IBffSessionStore>(Sessions);
            services.Configure<CognitoBffOptions>(builder.Configuration.GetSection("CognitoBff"));
            var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
            metadata.SigningKeys.Add(Key);
            var tokenEndpoint = new Mock<IHttpClientFactory>();
            tokenEndpoint.Setup(factory => factory.CreateClient(It.IsAny<string>()))
                .Returns(() => new HttpClient(new FakeHttpMessageHandler(ExchangeCode)));
            services.AddSingleton<ICognitoBffService>(provider => new CognitoBffService(tokenEndpoint.Object,
                provider.GetRequiredService<IDataProtectionProvider>(),
                provider.GetRequiredService<IOptions<CognitoBffOptions>>(), TimeProvider.System,
                new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata)));

            var legacy = builder.Configuration.GetValue("LegacyAuth:Enabled", true);
            services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "Application";
                    options.DefaultChallengeScheme = "Application";
                })
                .AddPolicyScheme("Application", null, options => options.ForwardDefaultSelector = context =>
                    ApplicationAuthenticationSchemeSelector.Select(context, legacy, bffReady))
                .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, _ => { })
                .AddScheme<AuthenticationSchemeOptions, BffSessionAuthenticationHandler>(
                    BffSessionAuthenticationHandler.SchemeName, _ => { });
            services.AddAuthorization(options => options.FallbackPolicy =
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

            _app = builder.Build();
            // TLS ends at the proxy in every deployment.
            _app.Use((context, next) => { context.Request.Scheme = "https"; return next(context); });
            _app.UseAuthentication();
            _app.UseMiddleware<BffCsrfMiddleware>();
            _app.UseAuthorization();
            _app.MapControllers();
        }

        public static async Task<AppHost> StartAsync(string? legacyAuthEnabled = "false", bool bffReady = true)
        {
            var host = new AppHost(legacyAuthEnabled, bffReady);
            await host._app.StartAsync();
            host._address = new Uri(host._app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            return host;
        }

        public Browser NewBrowser() => new(_address, this);

        /// <summary>The synthetic provider's sign-in page: returns a code bound to this authorization request.</summary>
        public string Authorize(string nonce)
        {
            var code = Guid.NewGuid().ToString("N");
            _nonces[code] = nonce;
            return code;
        }

        public async Task<T> QueryAsync<T>(Func<RecruiterReplyDbContext, Task<T>> query)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            return await query(scope.ServiceProvider.GetRequiredService<RecruiterReplyDbContext>());
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private HttpResponseMessage ExchangeCode(HttpRequestMessage request)
        {
            var form = QueryHelpers.ParseQuery(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            if (!_nonces.TryRemove(form["code"].ToString(), out var nonce)) return new HttpResponseMessage(HttpStatusCode.BadRequest);
            var idClaims = new List<Claim>
            {
                new("token_use", "id"), new("nonce", nonce), new("sub", SignedInAt.Subject),
                new("email", SignedInAt.Email), new("email_verified", "true"),
                new("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString())
            };
            if (SignedInAt.Google)
                idClaims.Add(new Claim("identities",
                    """{"userId":"100000000000000000001","providerName":"Google","providerType":"Google","issuer":null,"primary":"true"}""",
                    JsonClaimValueTypes.Json));
            var idToken = Token(ClientId, [.. idClaims]);
            var accessToken = Token(null, new Claim("token_use", "access"), new Claim("client_id", ClientId),
                new Claim("sub", SignedInAt.Subject), new Claim("scope", $"openid {ApiResource}/read"));
            const string refreshToken = "synthetic-refresh-token";
            IssuedTokens.AddRange([idToken, accessToken, refreshToken]);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { id_token = idToken, access_token = accessToken, refresh_token = refreshToken })
            };
        }

        private static string Token(string? audience, params Claim[] claims) => new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(Issuer, audience, claims, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
                new SigningCredentials(Key, SecurityAlgorithms.HmacSha256)));
    }

    /// <summary>Holds cookies like a browser and records everything the app sends back.</summary>
    private sealed class Browser(Uri address, AppHost host)
    {
        private readonly HttpClient _client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = address };

        public Dictionary<string, string> Cookies { get; } = [];
        public List<string> SetCookies { get; } = [];
        public string Transcript { get; private set; } = string.Empty;
        public Dictionary<string, Microsoft.Extensions.Primitives.StringValues>? LastAuthorization { get; private set; }
        public string? LastCallback { get; private set; }

        public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

        public Task<HttpResponseMessage> PostAsync(string path, object body) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) });

        /// <summary>Signs in and returns the page the app sends the browser to.</summary>
        public async Task<string> SignInAsync(string? provider = null)
        {
            var start = await GetAsync($"/api/auth/cognito/start{(provider is null ? "" : $"?provider={provider}")}");
            Assert.Equal(HttpStatusCode.OK, start.StatusCode);
            using var body = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
            LastAuthorization = QueryHelpers.ParseQuery(
                new Uri(body.RootElement.GetProperty("authorizationUrl").GetString()!).Query);
            if (provider is not null) Assert.Equal(provider, LastAuthorization["identity_provider"]);
            LastCallback = $"/api/auth/cognito/callback?code={host.Authorize(LastAuthorization["nonce"].ToString())}" +
                $"&state={Uri.EscapeDataString(LastAuthorization["state"].ToString())}";
            return (await GetAsync(LastCallback)).Headers.Location!.ToString();
        }

        public async Task<AuthUserDto> GetAccountAsync()
        {
            var response = await GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<AuthUserDto>())!;
        }

        public async Task<HttpResponseMessage> LogoutAsync()
        {
            using var csrf = JsonDocument.Parse(await (await GetAsync("/api/auth/csrf")).Content.ReadAsStringAsync());
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
            request.Headers.Add("X-CSRF-TOKEN", csrf.RootElement.GetProperty("token").GetString());
            request.Headers.Add("Origin", "https://dev.example.test");
            return await SendAsync(request);
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
        {
            if (Cookies.Count > 0)
                request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
            var response = await _client.SendAsync(request);
            Transcript += response.Headers + await response.Content.ReadAsStringAsync();
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var value in values)
                {
                    SetCookies.Add(value);
                    var pair = value.Split(';')[0].Split('=', 2);
                    if (pair[1].Length == 0) Cookies.Remove(pair[0]);
                    else Cookies[pair[0]] = pair[1];
                }
            }
            return response;
        }
    }

    private sealed class InMemorySessions : IBffSessionStore
    {
        public ConcurrentDictionary<string, BffSession> Active { get; } = new();

        public Task<string> CreateAsync(BffSession session, CancellationToken cancellationToken = default)
        {
            var id = Guid.NewGuid().ToString("N");
            Active[id] = session;
            return Task.FromResult(id);
        }

        public Task<BffSession?> GetAsync(string sessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Active.GetValueOrDefault(sessionId));

        public Task RevokeAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            Active.TryRemove(sessionId, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class AuthControllerOnly : Microsoft.AspNetCore.Mvc.ApplicationParts.IApplicationFeatureProvider<
        Microsoft.AspNetCore.Mvc.Controllers.ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<Microsoft.AspNetCore.Mvc.ApplicationParts.ApplicationPart> parts,
            Microsoft.AspNetCore.Mvc.Controllers.ControllerFeature feature)
        {
            foreach (var controller in feature.Controllers.Where(type => type != typeof(AuthController)).ToList())
                feature.Controllers.Remove(controller);
        }
    }
}
