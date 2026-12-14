using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RecruiterReply.Authentication;
using RecruiterReply.Controllers;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;

namespace RecruiterReply.Tests.Controllers;

// #712: one profile across explicitly linked email and Google sign-in methods.
public sealed class CognitoLinkingControllerTests
{
    private const string Issuer = "https://cognito-idp.us-east-1.amazonaws.com/us-east-1_test";
    private const string SessionId = "initiating-session";
    private const string LinkFailed = "https://dev.example.test/profile?error=cognito_link_failed";
    private const string LoginFailed = "https://dev.example.test/login?error=cognito_auth_failed";
    private const string ConfirmPage = "https://dev.example.test/profile?link=confirm";
    private const string Dashboard = "https://dev.example.test/dashboard";
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();

    [Theory]
    [InlineData(null, "Google")]
    [InlineData("google", "Google")]
    [InlineData("email", null)]
    public async Task LinkStartBindsUserSessionAndRequestedMethod(string? method, string? expectedProvider)
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var cognito = new FakeCognitoBff(Tokens(user, "subject", IdentityMethods.Google));
        var controller = CreateController(db, cognito);
        SignIn(controller, user.Id, "current-subject");

        var result = controller.CognitoLinkStart(method: method);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(user.Id, cognito.LastLinkUserId);
        Assert.Equal(expectedProvider, cognito.LastProvider);
        Assert.Equal(IdentityLinkService.SessionBinding(SessionId), cognito.LastSessionBinding);
    }

    [Fact]
    public async Task LinkStartRejectsUnknownMethodAndMissingSessionCookie()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var cognito = new FakeCognitoBff(Tokens(user, "subject", IdentityMethods.Google));
        var controller = CreateController(db, cognito);
        SignIn(controller, user.Id, "current-subject");
        Assert.IsType<BadRequestObjectResult>(controller.CognitoLinkStart(method: "saml"));

        SignIn(controller, user.Id, "current-subject", sessionCookie: null);
        Assert.Equal(401, Assert.IsType<ObjectResult>(controller.CognitoLinkStart()).StatusCode);
        Assert.Null(cognito.LastLinkUserId);
    }

    [Fact]
    public async Task EmailUserLinksGoogleAndBothMethodsReturnTheSameProfile()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "email-subject", IdentityMethods.Email));
        await db.SaveChangesAsync();

        var callback = await LinkCallbackAsync(db, user, "email-subject", "google-subject", IdentityMethods.Google);
        Assert.Equal(ConfirmPage, callback.Redirect);
        Assert.Single(db.UserIdentities); // nothing commits before confirmation

        var confirm = await ConfirmAsync(db, user, "email-subject", callback.PendingCookie);
        Assert.Equal("Linked", Outcome(confirm));

        Assert.Equal(user.Id, (await LoginAsync(db, "google-subject", IdentityMethods.Google)).UserId);
        Assert.Equal(user.Id, (await LoginAsync(db, "email-subject", IdentityMethods.Email)).UserId);
        AssertProfilePreserved(db, user);
        Assert.Equal(2, db.UserIdentities.Count(identity => identity.RevokedAt == null));
    }

    [Fact]
    public async Task GoogleUserProvesEmailCredentialAndBothMethodsReturnTheSameProfile()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        user.ProviderUserId = "google-subject";
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "google-subject", IdentityMethods.Google));
        await db.SaveChangesAsync();

        var callback = await LinkCallbackAsync(db, user, "google-subject", "email-subject", IdentityMethods.Email);
        Assert.Equal("Linked", Outcome(await ConfirmAsync(db, user, "google-subject", callback.PendingCookie)));

        Assert.Equal(user.Id, (await LoginAsync(db, "email-subject", IdentityMethods.Email)).UserId);
        Assert.Equal(user.Id, (await LoginAsync(db, "google-subject", IdentityMethods.Google)).UserId);
        Assert.Equal("google-subject", db.Users.Single().ProviderUserId);
        AssertProfilePreserved(db, user);
    }

    [Fact]
    public async Task GoogleReplacementKeepsEmailSignInAndRetiresTheOldGoogleIdentity()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.AddRange(NewIdentity(user, "email-subject", IdentityMethods.Email),
            NewIdentity(user, "old-google", IdentityMethods.Google));
        await db.SaveChangesAsync();

        var callback = await LinkCallbackAsync(db, user, "email-subject", "new-google", IdentityMethods.Google, replace: true);
        var confirm = await ConfirmAsync(db, user, "email-subject", callback.PendingCookie);

        Assert.Equal("Replaced", Outcome(confirm));
        Assert.NotNull(db.UserIdentities.Single(identity => identity.Subject == "old-google").RevokedAt);
        Assert.Equal(LoginFailed, (await LoginAsync(db, "old-google", IdentityMethods.Google)).Redirect);
        Assert.Equal(user.Id, (await LoginAsync(db, "new-google", IdentityMethods.Google)).UserId);
        Assert.Equal(user.Id, (await LoginAsync(db, "email-subject", IdentityMethods.Email)).UserId);
        AssertProfilePreserved(db, user);

        // A retired subject can never be linked again, to this or any profile.
        var relink = await LinkCallbackAsync(db, user, "email-subject", "old-google", IdentityMethods.Google, replace: true);
        Assert.Equal(LinkFailed, relink.Redirect);
    }

    [Fact]
    public async Task ReplacingTheIdentityOfTheCurrentSessionEndsThatSession()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "old-google", IdentityMethods.Google));
        await db.SaveChangesAsync();
        var sessions = new FakeSessionStore();

        var callback = await LinkCallbackAsync(db, user, "old-google", "new-google", IdentityMethods.Google, replace: true);
        var confirm = await ConfirmAsync(db, user, "old-google", callback.PendingCookie, sessions);

        Assert.Equal("ReplacedCurrentSession", Outcome(confirm));
        Assert.Contains(SessionId, sessions.Revoked);
    }

    [Fact]
    public async Task ExistingMethodIsNotReplacedWithoutExplicitIntent()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.AddRange(NewIdentity(user, "email-subject", IdentityMethods.Email),
            NewIdentity(user, "old-google", IdentityMethods.Google));
        await db.SaveChangesAsync();

        var callback = await LinkCallbackAsync(db, user, "email-subject", "new-google", IdentityMethods.Google);
        Assert.IsType<ConflictObjectResult>(await ConfirmAsync(db, user, "email-subject", callback.PendingCookie));

        Assert.Equal(2, db.UserIdentities.Count());
        Assert.All(db.UserIdentities, identity => Assert.Null(identity.RevokedAt));
    }

    [Fact]
    public async Task CancelIsSideEffectFreeAndClearsThePendingLink()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "email-subject", IdentityMethods.Email));
        await db.SaveChangesAsync();
        var callback = await LinkCallbackAsync(db, user, "email-subject", "google-subject", IdentityMethods.Google);

        var controller = CreateController(db, new FakeCognitoBff(Tokens(user, "unused", IdentityMethods.Google)));
        SignIn(controller, user.Id, "email-subject", pendingCookie: callback.PendingCookie);
        var pending = Assert.IsType<PendingIdentityLinkView>(Assert.IsType<OkObjectResult>(controller.CognitoLinkPending()).Value);
        Assert.Equal(IdentityMethods.Google, pending.Method);
        Assert.Equal("g***@example.com", pending.MaskedEmail);
        Assert.IsType<NoContentResult>(controller.CognitoLinkCancel());
        Assert.Contains(IdentityLinkService.PendingCookieName, controller.Response.Headers.SetCookie.ToString());

        Assert.Single(db.UserIdentities);
    }

    [Theory]
    [InlineData("other-session")]
    [InlineData("other-user")]
    [InlineData("expired")]
    [InlineData("tampered")]
    [InlineData("stale-reauth")]
    [InlineData("replay")]
    [InlineData("methods-changed")]
    public async Task ConfirmFailsClosed(string failure)
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        var other = NewUser();
        other.Email = "other@example.com";
        db.Users.AddRange(user, other);
        db.UserIdentities.Add(NewIdentity(user, "email-subject", IdentityMethods.Email));
        await db.SaveChangesAsync();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var callback = await LinkCallbackAsync(db, user, "email-subject", "google-subject", IdentityMethods.Google, clock: clock);
        var cookie = callback.PendingCookie;
        var sessionCookie = SessionId;
        var signedInUser = user.Id;
        var authTime = clock.GetUtcNow();
        switch (failure)
        {
            case "other-session": sessionCookie = "another-session"; break;
            case "other-user": signedInUser = other.Id; break;
            case "expired": clock.Now = clock.Now.AddMinutes(6); authTime = clock.Now; break;
            case "tampered": cookie = cookie[..^4] + "AAAA"; break;
            case "stale-reauth": clock.Now = clock.Now.AddMinutes(4); authTime = clock.Now.AddMinutes(-16); break;
            case "replay":
                Assert.Equal("Linked", Outcome(await ConfirmAsync(db, user, "email-subject", cookie, clock: clock)));
                break;
            case "methods-changed":
                db.UserIdentities.Add(NewIdentity(user, "concurrent-google", IdentityMethods.Google));
                await db.SaveChangesAsync();
                break;
        }
        var before = db.UserIdentities.AsNoTracking().Select(identity => new { identity.Subject, identity.RevokedAt }).ToList();

        var controller = CreateController(db, new FakeCognitoBff(Tokens(user, "unused", IdentityMethods.Google)), clock: clock);
        SignIn(controller, signedInUser, "email-subject", sessionCookie, cookie, authTime);
        var result = await controller.CognitoLinkConfirm(CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Equal(before, db.UserIdentities.AsNoTracking().Select(identity => new { identity.Subject, identity.RevokedAt }).ToList());
    }

    [Theory]
    [InlineData("wrong-session")]
    [InlineData("wrong-user")]
    [InlineData("wrong-issuer")]
    [InlineData("stale-identity")]
    [InlineData("unclassified-method")]
    [InlineData("owned-by-other")]
    [InlineData("legacy-owned-by-other")]
    public async Task CallbackFailsClosedWithoutCreatingAPendingLink(string failure)
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        var other = NewUser();
        other.Email = "other@example.com";
        db.Users.AddRange(user, other);
        if (failure == "owned-by-other") db.UserIdentities.Add(NewIdentity(other, "google-subject", IdentityMethods.Google));
        await db.SaveChangesAsync();
        var identity = Identity("google-subject", IdentityMethods.Google) with
        {
            Issuer = failure == "wrong-issuer" ? "https://wrong.example.test" : Issuer,
            AuthenticatedAt = DateTimeOffset.UtcNow.AddMinutes(failure == "stale-identity" ? -16 : 0),
            Method = failure == "unclassified-method" ? null : IdentityMethods.Google
        };
        var tokens = new CognitoTokenSet("access", null, "api/read", identity, user.Id, false,
            IdentityLinkService.SessionBinding(failure == "wrong-session" ? "another-session" : SessionId));
        var controller = CreateController(db, new FakeCognitoBff(tokens));
        SignIn(controller, failure == "wrong-user" ? other.Id : user.Id, "email-subject");

        if (failure == "legacy-owned-by-other")
        {
            other.AuthProvider = "cognito";
            other.ProviderUserId = "google-subject";
            await db.SaveChangesAsync();
            Assert.Equal(ConfirmPage, Assert.IsType<RedirectResult>(await controller.CognitoCallback("code", "state", CancellationToken.None)).Url);
            var pending = ExtractCookie(controller, IdentityLinkService.PendingCookieName);
            Assert.IsType<ConflictObjectResult>(await ConfirmAsync(db, user, "email-subject", pending));
        }
        else
        {
            Assert.Equal(LinkFailed, Assert.IsType<RedirectResult>(await controller.CognitoCallback("code", "state", CancellationToken.None)).Url);
            Assert.DoesNotContain(IdentityLinkService.PendingCookieName, controller.Response.Headers.SetCookie.ToString());
        }
        Assert.DoesNotContain(db.UserIdentities, row => row.UserId == user.Id);
    }

    [Theory]
    [InlineData("stale", "BffSession", Issuer)]
    [InlineData("future", "BffSession", Issuer)]
    [InlineData("recent", "EdgeSession", Issuer)]
    [InlineData("recent", "BffSession", "https://other.example.test")]
    [InlineData(null, "BffSession", Issuer)]
    public async Task LinkingRejectsUntrustedOrStaleAuthentication(string? age, string scheme, string issuer)
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var fake = new FakeCognitoBff(Tokens(user, "subject", IdentityMethods.Google));
        var controller = CreateController(db, fake);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.HttpContext.Request.Headers.Cookie = $"{BffSessionAuthenticationHandler.CookieName}={SessionId}";
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user.Id.ToString()), new("cognito_issuer", issuer) };
        if (age is not null)
            claims.Add(new Claim("auth_time", DateTimeOffset.UtcNow.AddMinutes(
                age == "stale" ? -16 : age == "future" ? 5 : 0).ToUnixTimeSeconds().ToString()));
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, scheme));

        Assert.Equal(401, Assert.IsType<ObjectResult>(controller.CognitoLinkStart()).StatusCode);
        Assert.Null(fake.LastLinkUserId);
        Assert.Equal(LinkFailed, Assert.IsType<RedirectResult>(await controller.CognitoCallback("code", "state", CancellationToken.None)).Url);
        Assert.Empty(db.UserIdentities);
    }

    [Fact]
    public async Task LegacyUnclassifiedIdentityIsClassifiedOnlyByAVerifiedSignIn()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "legacy-subject", method: null));
        await db.SaveChangesAsync();

        // Linking is refused while the existing row is unclassified.
        var callback = await LinkCallbackAsync(db, user, "legacy-subject", "google-subject", IdentityMethods.Google);
        Assert.IsType<ConflictObjectResult>(await ConfirmAsync(db, user, "legacy-subject", callback.PendingCookie));
        Assert.Single(db.UserIdentities);

        Assert.Equal(user.Id, (await LoginAsync(db, "legacy-subject", IdentityMethods.Email)).UserId);
        Assert.Equal(IdentityMethods.Email, db.UserIdentities.Single().Method);

        callback = await LinkCallbackAsync(db, user, "legacy-subject", "google-subject", IdentityMethods.Google);
        Assert.Equal("Linked", Outcome(await ConfirmAsync(db, user, "legacy-subject", callback.PendingCookie)));
    }

    [Theory]
    [InlineData(IdentityMethods.Google)]
    [InlineData(null)]
    public async Task SignInWithADifferentOrUnverifiedMethodThanTheLinkedRowFails(string? method)
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "email-subject", IdentityMethods.Email));
        await db.SaveChangesAsync();

        Assert.Equal(LoginFailed, (await LoginAsync(db, "email-subject", method)).Redirect);
    }

    [Fact]
    public async Task SameEmailAloneNeverLinksOrProvisions()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "email-subject", IdentityMethods.Email));
        await db.SaveChangesAsync();

        Assert.Equal(LoginFailed, (await LoginAsync(db, "google-subject", IdentityMethods.Google, user.Email)).Redirect);
        Assert.Single(db.Users);
        Assert.Single(db.UserIdentities);
    }

    [Fact]
    public async Task DisplacedLegacySubjectCannotReattach()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        user.AuthProvider = "cognito";
        user.ProviderUserId = "old-subject";
        db.Users.Add(user);
        db.UserIdentities.Add(NewIdentity(user, "new-subject", IdentityMethods.Email));
        await db.SaveChangesAsync();

        var login = await LoginAsync(db, "old-subject", IdentityMethods.Email);

        Assert.Equal(LoginFailed, login.Redirect);
        Assert.Single(db.Users);
    }

    [Fact]
    public async Task LegacyOnlyLoginCreatesAClassifiedCanonicalMapping()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        user.AuthProvider = "cognito";
        user.ProviderUserId = "old-subject";
        db.Users.Add(user);
        await db.SaveChangesAsync();

        Assert.Equal(user.Id, (await LoginAsync(db, "old-subject", IdentityMethods.Email)).UserId);
        var row = Assert.Single(db.UserIdentities);
        Assert.Equal(IdentityMethods.Email, row.Method);
    }

    [Fact]
    public async Task DatabaseWriteFailureOnConfirmLeavesNoPartialAssociation()
    {
        var options = new DbContextOptionsBuilder<RecruiterReplyDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new FailingWriteDb(options);
        var user = NewUser();
        db.Users.Add(user);
        db.UserIdentities.AddRange(NewIdentity(user, "email-subject", IdentityMethods.Email),
            NewIdentity(user, "old-google", IdentityMethods.Google));
        await db.SaveChangesAsync();
        var callback = await LinkCallbackAsync(db, user, "email-subject", "new-google", IdentityMethods.Google, replace: true);
        db.FailWrites = true;
        var sessions = new FakeSessionStore();

        Assert.IsType<ConflictObjectResult>(await ConfirmAsync(db, user, "email-subject", callback.PendingCookie, sessions));

        Assert.Empty(sessions.Revoked);
        db.ChangeTracker.Clear();
        Assert.Equal(2, db.UserIdentities.Count());
        Assert.All(db.UserIdentities, identity => Assert.Null(identity.RevokedAt));
    }

    [Fact]
    public async Task OrdinaryLoginStoresOriginalSignedTimeRatherThanIssuanceTime()
    {
        await using var db = TestDb.Create();
        var original = DateTimeOffset.UtcNow.AddHours(-1);
        var sessions = new FakeSessionStore();
        var controller = CreateController(db, new FakeCognitoBff(new CognitoTokenSet("access", null, "api/read",
            Identity("new-subject", IdentityMethods.Email) with { AuthenticatedAt = original })), sessions);

        Assert.Equal(Dashboard, Assert.IsType<RedirectResult>(await controller.CognitoCallback("code", "state", CancellationToken.None)).Url);
        Assert.NotNull(sessions.CreatedSession);
        Assert.Equal(original, sessions.CreatedSession.AuthenticatedAt);
        Assert.Equal(Issuer, sessions.CreatedSession.Issuer);
    }

    [Fact]
    public async Task IdentitiesListsActiveMethodsWithMaskedEmails()
    {
        await using var db = TestDb.Create();
        var user = NewUser();
        db.Users.Add(user);
        var revoked = NewIdentity(user, "old-google", IdentityMethods.Google);
        revoked.RevokedAt = DateTime.UtcNow;
        db.UserIdentities.AddRange(NewIdentity(user, "email-subject", IdentityMethods.Email), revoked);
        await db.SaveChangesAsync();
        var controller = CreateController(db, new FakeCognitoBff(Tokens(user, "unused", IdentityMethods.Google)));
        SignIn(controller, user.Id, "email-subject");

        var list = Assert.IsAssignableFrom<IReadOnlyList<LinkedIdentityView>>(
            Assert.IsType<OkObjectResult>(await controller.Identities(CancellationToken.None)).Value);

        var only = Assert.Single(list);
        Assert.Equal(IdentityMethods.Email, only.Method);
        Assert.Equal("e***@example.com", only.MaskedEmail);
        Assert.True(only.CurrentSession);
    }

    // Helpers

    private async Task<(string Redirect, string PendingCookie)> LinkCallbackAsync(RecruiterReplyDbContext db, UserEntity user,
        string currentSubject, string newSubject, string method, bool replace = false, MutableTimeProvider? clock = null)
    {
        var identity = Identity(newSubject, method) with { AuthenticatedAt = clock?.GetUtcNow() ?? DateTimeOffset.UtcNow };
        var tokens = new CognitoTokenSet("access", null, "api/read", identity, user.Id, replace,
            IdentityLinkService.SessionBinding(SessionId));
        var controller = CreateController(db, new FakeCognitoBff(tokens), clock: clock);
        SignIn(controller, user.Id, currentSubject, authTime: clock?.GetUtcNow());
        var redirect = Assert.IsType<RedirectResult>(await controller.CognitoCallback("code", "state", CancellationToken.None)).Url;
        return (redirect, redirect == ConfirmPage ? ExtractCookie(controller, IdentityLinkService.PendingCookieName) : string.Empty);
    }

    private async Task<IActionResult> ConfirmAsync(RecruiterReplyDbContext db, UserEntity user, string currentSubject,
        string pendingCookie, FakeSessionStore? sessions = null, MutableTimeProvider? clock = null)
    {
        var controller = CreateController(db, new FakeCognitoBff(Tokens(user, "unused", IdentityMethods.Google)), sessions, clock);
        SignIn(controller, user.Id, currentSubject, pendingCookie: pendingCookie, authTime: clock?.GetUtcNow());
        var result = await controller.CognitoLinkConfirm(CancellationToken.None);
        Assert.Contains($"{IdentityLinkService.PendingCookieName}=;", controller.Response.Headers.SetCookie.ToString());
        db.ChangeTracker.Clear();
        return result;
    }

    private async Task<(string Redirect, Guid? UserId)> LoginAsync(RecruiterReplyDbContext db, string subject, string? method,
        string? email = null)
    {
        var sessions = new FakeSessionStore();
        var identity = Identity(subject, method ?? IdentityMethods.Email) with { Method = method };
        if (email is not null) identity = identity with { Email = email };
        var controller = CreateController(db, new FakeCognitoBff(new CognitoTokenSet("access", null, "api/read", identity)), sessions);
        var redirect = Assert.IsType<RedirectResult>(await controller.CognitoCallback("code", "state", CancellationToken.None)).Url;
        db.ChangeTracker.Clear();
        return (redirect, sessions.CreatedSession?.UserId);
    }

    private static string? Outcome(IActionResult result)
    {
        var value = Assert.IsType<OkObjectResult>(result).Value!;
        return value.GetType().GetProperty("outcome")!.GetValue(value) as string;
    }

    private static string ExtractCookie(ControllerBase controller, string name)
    {
        var header = controller.Response.Headers.SetCookie.Single(value => value!.StartsWith(name + "="))!;
        return Uri.UnescapeDataString(header[(name.Length + 1)..header.IndexOf(';')]);
    }

    private static void AssertProfilePreserved(RecruiterReplyDbContext db, UserEntity original)
    {
        var user = db.Users.AsNoTracking().Single(candidate => candidate.Id == original.Id);
        Assert.Equal("existing@example.com", user.Email);
        Assert.Equal("customer-test", user.StripeCustomerId);
        Assert.Equal("subscription-test", user.StripeSubscriptionId);
        Assert.Equal("professional", user.SubscriptionTier);
    }

    private static UserEntity NewUser() => new()
    {
        Id = Guid.NewGuid(), Email = "existing@example.com", PasswordHash = "unchanged-password",
        AuthProvider = "cognito", IsActive = true, StripeCustomerId = "customer-test",
        StripeSubscriptionId = "subscription-test", SubscriptionTier = "professional",
        CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
    };

    private static UserIdentityEntity NewIdentity(UserEntity user, string subject, string? method) => new()
    {
        Id = Guid.NewGuid(), UserId = user.Id, Provider = "cognito", Subject = subject, Method = method,
        Email = method == IdentityMethods.Google ? "google.user@example.com" : user.Email,
        CreatedAt = DateTime.UtcNow, LastUsedAt = DateTime.UtcNow
    };

    private static CognitoIdentity Identity(string subject, string method)
        => new(subject, method == IdentityMethods.Google ? "google.user@example.com" : "existing@example.com",
            null, null, Issuer, DateTimeOffset.UtcNow, method);

    private static CognitoTokenSet Tokens(UserEntity user, string subject, string method)
        => new("access", null, "api/read", Identity(subject, method), user.Id, false,
            IdentityLinkService.SessionBinding(SessionId));

    private static void SignIn(AuthController controller, Guid userId, string currentSubject,
        string? sessionCookie = SessionId, string? pendingCookie = null, DateTimeOffset? authTime = null)
    {
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var cookies = new List<string>();
        if (sessionCookie is not null) cookies.Add($"{BffSessionAuthenticationHandler.CookieName}={sessionCookie}");
        if (pendingCookie is not null) cookies.Add($"{IdentityLinkService.PendingCookieName}={Uri.EscapeDataString(pendingCookie)}");
        if (cookies.Count > 0) controller.HttpContext.Request.Headers.Cookie = string.Join("; ", cookies);
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim("auth_time", (authTime ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString()),
            new Claim("cognito_issuer", Issuer),
            new Claim("cognito_sub", currentSubject)
        }, BffSessionAuthenticationHandler.SchemeName));
    }

    private AuthController CreateController(RecruiterReplyDbContext db, FakeCognitoBff cognito,
        FakeSessionStore? sessionStore = null, MutableTimeProvider? clock = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "a-sufficiently-long-test-signing-key-1234567890",
            ["Frontend:BaseUrl"] = "https://dev.example.test",
            ["CognitoBff:Issuer"] = Issuer,
            ["CognitoBff:ClientId"] = "client-id"
        }).Build();
        var links = new IdentityLinkService(db, _protection, NullLogger<IdentityLinkService>.Instance);
        return new AuthController(db, new PasswordHashService(), new JwtTokenService(config), new Mock<IGoogleAuthService>().Object,
            config, NullLogger<AuthController>.Instance, cognitoBff: cognito, bffSessions: sessionStore ?? new FakeSessionStore(),
            timeProvider: clock, identityLinks: links)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
    }

    private sealed class FailingWriteDb(DbContextOptions<RecruiterReplyDbContext> options)
        : RecruiterReplyDbContext(options)
    {
        public bool FailWrites { get; set; }
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => FailWrites ? throw new DbUpdateException("Simulated unique-constraint conflict")
                : base.SaveChangesAsync(cancellationToken);
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeCognitoBff(CognitoTokenSet tokens) : ICognitoBffService
    {
        public Guid? LastLinkUserId { get; private set; }
        public string? LastProvider { get; private set; }
        public string? LastSessionBinding { get; private set; }

        public string BeginLogin(HttpContext context, string? identityProvider = null, Guid? linkUserId = null,
            bool replaceExistingIdentity = false, string? linkSessionBinding = null)
        {
            LastProvider = identityProvider;
            LastLinkUserId = linkUserId;
            LastSessionBinding = linkSessionBinding;
            return "https://cognito.example.test";
        }

        public Task<CognitoTokenSet> CompleteLoginAsync(HttpContext context, string code, string state, CancellationToken cancellationToken = default)
            => Task.FromResult(tokens);
    }

    private sealed class FakeSessionStore : IBffSessionStore
    {
        public BffSession? CreatedSession { get; private set; }
        public List<string> Revoked { get; } = [];
        public Task<string> CreateAsync(BffSession session, CancellationToken cancellationToken = default)
        {
            CreatedSession = session;
            return Task.FromResult("session-id");
        }
        public Task<BffSession?> GetAsync(string sessionId, CancellationToken cancellationToken = default) => Task.FromResult<BffSession?>(null);
        public Task RevokeAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            Revoked.Add(sessionId);
            return Task.CompletedTask;
        }
    }
}
