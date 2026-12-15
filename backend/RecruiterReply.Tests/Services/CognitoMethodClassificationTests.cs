using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq;
using RecruiterReply.Entities;
using RecruiterReply.Models;
using RecruiterReply.Services;

namespace RecruiterReply.Tests.Services;

// #712: the sign-in method comes only from the signed ID token, and linking must prove the
// method that was requested.
public sealed class CognitoMethodClassificationTests
{
    private const string Issuer = "https://issuer.example.test";
    private const string Resource = "https://api.example.test";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes(
        "synthetic-local-test-signing-key-not-a-real-provider-secret"));
    private static readonly object GoogleIdentity = new Dictionary<string, object?>
    {
        ["userId"] = "1234567890", ["providerName"] = "Google", ["providerType"] = "Google",
        ["issuer"] = null, ["primary"] = "true", ["dateCreated"] = "1700000000000"
    };

    public static TheoryData<string, object[]?, string?> Shapes => new()
    {
        { "email", null, IdentityMethods.Email },
        { "google", [GoogleIdentity], IdentityMethods.Google },
        { "saml", [new Dictionary<string, object?> { ["providerType"] = "SAML", ["providerName"] = "Corp" }], null },
        { "two", [GoogleIdentity, GoogleIdentity], null },
        { "no-type", [new Dictionary<string, object?> { ["providerName"] = "Google" }], null },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task SignedIdentitiesClaimDecidesTheMethod(string label, object[]? identities, string? expected)
    {
        _ = label;
        var service = Service(new Mock<IHttpClientFactory>().Object);
        var identity = await service.ValidateIdentityAsync(IdToken("nonce", identities), "nonce", CancellationToken.None);
        Assert.Equal(expected, identity.Method);
    }

    [Fact]
    public void MalformedIdentitiesClaimIsUnclassified()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("identities", "{not json")]));
        Assert.Null(CognitoBffService.ClassifyMethod(principal));
    }

    [Theory]
    // provider requested, link?, token identities, expected method or null for rejection
    [InlineData("Google", false, "google", IdentityMethods.Google)]
    [InlineData("Google", false, "email", null)]
    [InlineData(null, false, "google", IdentityMethods.Google)]
    [InlineData(null, false, "email", IdentityMethods.Email)]
    [InlineData(null, false, "saml", null)]
    [InlineData("Google", true, "google", IdentityMethods.Google)]
    [InlineData("Google", true, "email", null)]
    [InlineData(null, true, "email", IdentityMethods.Email)]
    [InlineData(null, true, "google", null)]
    public async Task CallbackEnforcesTheRequestedMethod(string? provider, bool link, string token, string? expected)
    {
        object[]? identities = token switch
        {
            "google" => [GoogleIdentity],
            "saml" => [new Dictionary<string, object?> { ["providerType"] = "SAML" }],
            _ => null
        };
        var handler = new TokenEndpoint();
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(candidate => candidate.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler));
        var service = Service(factory.Object);
        var start = new DefaultHttpContext();
        var linkUserId = link ? Guid.NewGuid() : (Guid?)null;
        var query = QueryHelpers.ParseQuery(new Uri(service.BeginLogin(start, provider, linkUserId,
            linkSessionBinding: link ? "session-binding" : null)).Query);
        handler.IdToken = IdToken(query["nonce"].ToString(), identities);
        var callback = new DefaultHttpContext();
        callback.Request.Headers.Cookie = start.Response.Headers.SetCookie.ToString().Split(';')[0];

        if (expected is null)
        {
            await Assert.ThrowsAsync<SecurityTokenValidationException>(() =>
                service.CompleteLoginAsync(callback, "code", query["state"].ToString()));
            return;
        }
        var tokens = await service.CompleteLoginAsync(callback, "code", query["state"].ToString());
        Assert.Equal(expected, tokens.Identity.Method);
        Assert.Equal(linkUserId, tokens.LinkUserId);
        Assert.Equal(link ? "session-binding" : null, tokens.LinkSessionBinding);
    }

    [Fact]
    public void LinkingWithoutASessionBindingIsRefused()
    {
        var service = Service(new Mock<IHttpClientFactory>().Object);
        Assert.Throws<InvalidOperationException>(() =>
            service.BeginLogin(new DefaultHttpContext(), "Google", Guid.NewGuid()));
    }

    private static CognitoBffService Service(IHttpClientFactory factory)
    {
        var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
        metadata.SigningKeys.Add(Key);
        return new CognitoBffService(factory, new EphemeralDataProtectionProvider(), Options.Create(new CognitoBffOptions
            {
                Enabled = true, Issuer = Issuer, ClientId = "client", ClientSecret = "synthetic-secret",
                Domain = "https://application.auth.example.test", ResourceIdentifier = Resource,
                RedirectUri = "https://api.example.test/api/auth/cognito/callback"
            }),
            metadata: new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata));
    }

    private static string IdToken(string nonce, object[]? identities)
    {
        var payload = new JwtPayload(Issuer, "client", new List<Claim>
        {
            new("sub", "subject"), new("email", "user@example.com"), new("email_verified", "true"),
            new("nonce", nonce), new("token_use", "id"),
            new("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
        }, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5));
        if (identities is not null) payload["identities"] = identities;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            new JwtHeader(new SigningCredentials(Key, SecurityAlgorithms.HmacSha256)), payload));
    }

    private static string AccessToken()
        => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer, null, new List<Claim>
        {
            new("sub", "subject"), new("token_use", "access"), new("client_id", "client"),
            new("scope", $"openid {Resource}/read")
        }, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(Key, SecurityAlgorithms.HmacSha256)));

    private sealed class TokenEndpoint : HttpMessageHandler
    {
        public string IdToken { get; set; } = string.Empty;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new Dictionary<string, string>
                {
                    ["access_token"] = AccessToken(), ["id_token"] = IdToken, ["scope"] = $"openid {Resource}/read"
                })
            });
    }
}
