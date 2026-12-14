using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using RecruiterReply.Entities;
using RecruiterReply.Models;

namespace RecruiterReply.Services;

public sealed record CognitoLoginRequest(string AuthorizationUrl);
// Method is the sign-in method proven by the signed ID token (IdentityMethods), or null when
// the token cannot be classified. Null never links or creates an identity.
public sealed record CognitoIdentity(string Subject, string Email, string? FirstName, string? LastName,
    string? Issuer = null, DateTimeOffset? AuthenticatedAt = null, string? Method = null);
public sealed record CognitoTokenSet(string AccessToken, string? RefreshToken, string Scope, CognitoIdentity Identity,
    Guid? LinkUserId = null, bool ReplaceExistingIdentity = false, string? LinkSessionBinding = null);

public interface ICognitoBffService
{
    string BeginLogin(HttpContext context, string? identityProvider = null, Guid? linkUserId = null,
        bool replaceExistingIdentity = false, string? linkSessionBinding = null);
    Task<CognitoTokenSet> CompleteLoginAsync(HttpContext context, string code, string state, CancellationToken cancellationToken = default);
}

public sealed class CognitoBffService : ICognitoBffService
{
    private const string ApprovedDevNativeOrigin = "https://app-auth-dev.recruiterreply.com";
    private const string StateCookie = "__Host-rr_oauth_state";
    private const string StatePurpose = "recruiterreply-cognito-bff-state-v1";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IDataProtector _protector;
    private readonly CognitoBffOptions _options;
    private readonly IConfigurationManager<OpenIdConnectConfiguration> _metadata;
    private readonly TimeProvider _timeProvider;

    public CognitoBffService(IHttpClientFactory httpClientFactory, IDataProtectionProvider dataProtection,
        IOptions<CognitoBffOptions> options, TimeProvider? timeProvider = null,
        IConfigurationManager<OpenIdConnectConfiguration>? metadata = null)
    {
        _httpClientFactory = httpClientFactory;
        _protector = dataProtection.CreateProtector(StatePurpose);
        _options = options.Value;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _metadata = metadata ?? new ConfigurationManager<OpenIdConnectConfiguration>(
            $"{_options.Issuer.TrimEnd('/')}/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever { RequireHttps = true });
    }

    public string BeginLogin(HttpContext context, string? identityProvider = null, Guid? linkUserId = null,
        bool replaceExistingIdentity = false, string? linkSessionBinding = null)
    {
        EnsureConfigured();
        if (linkUserId is not null && string.IsNullOrWhiteSpace(linkSessionBinding))
            throw new InvalidOperationException("Identity linking must be bound to the initiating session.");
        var endpointKind = identityProvider is null && linkUserId is null && _options.NativeEndpointEnabled
            ? OAuthEndpointKind.Native
            : OAuthEndpointKind.Primary;
        var endpoint = ResolveEndpoint(endpointKind);
        var startedAt = _timeProvider.GetUtcNow();
        var state = RandomUrlToken(32);
        var verifier = RandomUrlToken(48);
        var nonce = RandomUrlToken(32);
        var statePayload = JsonSerializer.Serialize(new OAuthState(state, verifier, nonce,
            startedAt.AddMinutes(5), linkUserId, replaceExistingIdentity, startedAt, endpointKind, endpoint,
            endpointKind == OAuthEndpointKind.Native ? _options.NativeDomainVerifiedUserPoolId : null,
            RequestedMethod(identityProvider), linkUserId is null ? null : linkSessionBinding));
        var protectedState = _protector.Protect(statePayload);
        context.Response.Cookies.Append(StateCookie, protectedState, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            // __Host- cookies must use the root path; otherwise browsers reject
            // the state cookie before the authorization callback can read it.
            Path = "/",
            MaxAge = TimeSpan.FromMinutes(5)
        });

        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = _options.ClientId,
            ["redirect_uri"] = _options.RedirectUri,
            ["scope"] = $"openid email profile {ApiScope("read")} {ApiScope("write")}",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = challenge,
            ["resource"] = _options.ResourceIdentifier
        };
        if (!string.IsNullOrWhiteSpace(identityProvider))
        {
            query["identity_provider"] = identityProvider;
        }
        else
        {
            // The independent Dev/Test perimeter establishes a Cognito managed-login
            // session before the application login begins. Force an interactive
            // native sign-in here so "Continue with email" cannot silently reuse
            // that perimeter SSO session as the application identity.
            query["prompt"] = "login";
        }
        return $"{endpoint}/oauth2/authorize?{string.Join('&', query.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"))}";
    }

    public async Task<CognitoTokenSet> CompleteLoginAsync(HttpContext context, string code, string state,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var protectedState = context.Request.Cookies[StateCookie];
        context.Response.Cookies.Delete(StateCookie, new CookieOptions { Path = "/", Secure = true, HttpOnly = true });
        if (string.IsNullOrWhiteSpace(protectedState) || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            throw new InvalidOperationException("Invalid Cognito callback.");

        OAuthState saved;
        try { saved = JsonSerializer.Deserialize<OAuthState>(_protector.Unprotect(protectedState))!; }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { throw new InvalidOperationException("Invalid Cognito callback state.", ex); }
        if (saved is null || saved.ExpiresAt <= _timeProvider.GetUtcNow() || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(saved.State), Encoding.UTF8.GetBytes(state)))
            throw new InvalidOperationException("Invalid Cognito callback state.");
        var endpoint = ResolveEndpoint(saved.EndpointKind);
        if (saved.Endpoint is not null && !string.Equals(saved.Endpoint, endpoint, StringComparison.Ordinal)
            || saved.Endpoint is null && saved.EndpointKind != OAuthEndpointKind.Primary
            || saved.EndpointKind == OAuthEndpointKind.Native
                && (!string.Equals(saved.UserPoolId, _options.NativeDomainVerifiedUserPoolId, StringComparison.Ordinal)
                    || saved.StartedAt is null))
            throw new InvalidOperationException("Cognito endpoint binding changed.");

        // Endpoint and same-pool ownership are validated before the request body
        // materializes the client secret or an HTTP client is created.
        var token = await ExchangeAuthorizationCodeAsync(endpoint, code, saved.Verifier, cancellationToken);
        var identity = await ValidateIdentityAsync(token.IdToken, saved.Nonce, cancellationToken);
        if (saved.EndpointKind == OAuthEndpointKind.Native
            && (identity.AuthenticatedAt is null || saved.StartedAt is null
                || !IsAuthenticationAtOrAfterTransaction(identity.AuthenticatedAt.Value, saved.StartedAt.Value)))
            throw new SecurityTokenValidationException("Native application authentication predates its transaction.");
        // Linking must prove the method that was requested. An ordinary sign-in through the
        // provider-unspecified page may still use any method the page offers.
        if (identity.Method is null
            || (saved.LinkUserId is not null || saved.RequestedMethod == IdentityMethods.Google)
                && identity.Method != saved.RequestedMethod)
            throw new SecurityTokenValidationException("Cognito sign-in method does not match the request.");
        var accessPrincipal = await ValidateAccessTokenAsync(token.AccessToken, cancellationToken);
        var scopes = accessPrincipal.FindFirst("scope")?.Value ?? token.Scope ?? string.Empty;
        if (!scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(scope =>
            scope is not null && (scope == ApiScope("read") || scope == ApiScope("write"))))
            throw new SecurityTokenValidationException("Cognito access token has no usable API scope.");
        return new CognitoTokenSet(token.AccessToken, token.RefreshToken, scopes, identity, saved.LinkUserId,
            saved.ReplaceExistingIdentity, saved.LinkSessionBinding);
    }

    private async Task<CognitoTokenResponse> ExchangeAuthorizationCodeAsync(string endpoint, string code,
        string verifier, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/oauth2/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = _options.ClientId,
                ["client_secret"] = _options.ClientSecret, ["code"] = code,
                ["redirect_uri"] = _options.RedirectUri, ["code_verifier"] = verifier
            })
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _httpClientFactory.CreateClient().SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Cognito token exchange failed.");
        return await response.Content.ReadFromJsonAsync<CognitoTokenResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Cognito token response was empty.");
    }

    internal async Task<CognitoIdentity> ValidateIdentityAsync(string idToken, string nonce, CancellationToken cancellationToken)
    {
        var configuration = await _metadata.GetConfigurationAsync(cancellationToken);
        var validation = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = _options.Issuer,
            ValidateAudience = true, ValidAudience = _options.ClientId,
            ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30),
            ValidateIssuerSigningKey = true, IssuerSigningKeys = configuration.SigningKeys,
            NameClaimType = "sub"
        };
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
            .ValidateToken(idToken, validation, out var validated);
        if (validated is not JwtSecurityToken jwt || jwt.Payload.GetValueOrDefault("token_use")?.ToString() != "id"
            || principal.FindFirst("nonce")?.Value != nonce)
            throw new SecurityTokenValidationException("Invalid Cognito ID token use or nonce.");
        var subject = principal.FindFirst("sub")?.Value;
        var email = principal.FindFirst("email")?.Value;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email) ||
            !string.Equals(principal.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase))
            throw new SecurityTokenValidationException("Cognito identity is incomplete or unverified.");
        return new CognitoIdentity(subject, email.Trim().ToLowerInvariant(), principal.FindFirst("given_name")?.Value,
            principal.FindFirst("family_name")?.Value, _options.Issuer,
            AuthenticationFreshness.ReadSignedAuthTime(principal.FindFirst("auth_time")?.Value, _timeProvider.GetUtcNow()),
            ClassifyMethod(principal));
    }

    // Cognito adds a signed "identities" claim only to federated users. This app never links
    // users inside the pool (AdminLinkProviderForUser), so a token with no identities claim is
    // a native email user and a token with exactly one Google identity is a Google user. Any
    // other shape is unclassified and fails closed. The username prefix, email domain and
    // requested provider are never used to decide the method.
    internal static string? ClassifyMethod(ClaimsPrincipal principal)
    {
        var claims = principal.FindAll("identities").ToList();
        if (claims.Count == 0) return IdentityMethods.Email;
        var providers = new List<string?>();
        try
        {
            foreach (var claim in claims)
            {
                using var document = JsonDocument.Parse(claim.Value);
                var elements = document.RootElement.ValueKind == JsonValueKind.Array
                    ? document.RootElement.EnumerateArray().ToList()
                    : [document.RootElement];
                foreach (var element in elements)
                {
                    if (element.ValueKind != JsonValueKind.Object) return null;
                    providers.Add(element.TryGetProperty("providerType", out var type)
                        && type.ValueKind == JsonValueKind.String ? type.GetString() : null);
                }
            }
        }
        catch (JsonException) { return null; }
        return providers is ["Google"] ? IdentityMethods.Google : null;
    }

    private static string RequestedMethod(string? identityProvider)
        => string.Equals(identityProvider, "Google", StringComparison.OrdinalIgnoreCase)
            ? IdentityMethods.Google
            : IdentityMethods.Email;

    private async Task<ClaimsPrincipal> ValidateAccessTokenAsync(string accessToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ResourceIdentifier))
            throw new InvalidOperationException("Cognito BFF resource identifier is not configured.");
        var configuration = await _metadata.GetConfigurationAsync(cancellationToken);
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = _options.Issuer,
            // Cognito access tokens for this resource-server flow do not emit
            // an aud claim. The signed issuer, client_id, token_use, lifetime,
            // and required API scopes below provide the authorization boundary.
            ValidateAudience = false,
            ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30),
            ValidateIssuerSigningKey = true, IssuerSigningKeys = configuration.SigningKeys
        };
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
            .ValidateToken(accessToken, parameters, out var validated);
        if (validated is not JwtSecurityToken jwt || jwt.Payload.GetValueOrDefault("token_use")?.ToString() != "access"
            || principal.FindFirst("client_id")?.Value != _options.ClientId)
            throw new SecurityTokenValidationException("Invalid Cognito access token use or client.");
        return principal;
    }

    private void EnsureConfigured()
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.Issuer) || string.IsNullOrWhiteSpace(_options.ClientId)
            || string.IsNullOrWhiteSpace(_options.ClientSecret) || string.IsNullOrWhiteSpace(_options.Domain)
            || string.IsNullOrWhiteSpace(_options.ResourceIdentifier)
            || string.IsNullOrWhiteSpace(_options.RedirectUri))
            throw new InvalidOperationException("Cognito BFF is not configured.");
    }

    private string ResolveEndpoint(OAuthEndpointKind endpointKind)
    {
        if (endpointKind == OAuthEndpointKind.Primary)
            return NormalizeOrigin(_options.Domain, "Cognito BFF domain");
        if (endpointKind != OAuthEndpointKind.Native || !_options.NativeEndpointEnabled)
            throw new InvalidOperationException("Native Cognito endpoint is disabled.");

        var endpoint = NormalizeOrigin(_options.NativeDomain, "Native Cognito endpoint");
        if (!string.Equals(endpoint, ApprovedDevNativeOrigin, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(_options.NativeDomainVerifiedUserPoolId)
            || !TryReadIssuerPoolId(_options.Issuer, out var issuerPoolId)
            || !string.Equals(issuerPoolId, _options.NativeDomainVerifiedUserPoolId, StringComparison.Ordinal))
            throw new InvalidOperationException("Native Cognito endpoint ownership is not approved for this user pool.");
        return endpoint;
    }

    private static string NormalizeOrigin(string value, string name)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException($"{name} is not a trusted HTTPS origin.");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static bool TryReadIssuerPoolId(string issuer, out string poolId)
    {
        poolId = string.Empty;
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "cognito-idp.us-east-1.amazonaws.com", StringComparison.Ordinal)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 1) return false;
        poolId = segments[0];
        return true;
    }

    internal static bool IsAuthenticationAtOrAfterTransaction(
        DateTimeOffset authenticatedAt, DateTimeOffset transactionStartedAt)
        => authenticatedAt.ToUnixTimeSeconds() >= transactionStartedAt.ToUnixTimeSeconds();

    private string ApiScope(string scopeName) => $"{_options.ResourceIdentifier.TrimEnd('/')}/{scopeName}";

    private static string RandomUrlToken(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private enum OAuthEndpointKind { Primary, Native }

    private sealed record OAuthState(string State, string Verifier, string Nonce, DateTimeOffset ExpiresAt,
        Guid? LinkUserId, bool ReplaceExistingIdentity, DateTimeOffset? StartedAt = null,
        OAuthEndpointKind EndpointKind = OAuthEndpointKind.Primary, string? Endpoint = null, string? UserPoolId = null,
        string? RequestedMethod = null, string? LinkSessionBinding = null);
    internal sealed class CognitoTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("id_token")]
        public string IdToken { get; set; } = string.Empty;

        [JsonPropertyName("scope")]
        public string? Scope { get; set; }
    }
}
