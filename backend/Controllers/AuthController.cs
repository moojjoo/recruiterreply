using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Extensions;
using RecruiterReply.Models;
using RecruiterReply.Services;
using RecruiterReply.Authentication;

namespace RecruiterReply.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly RecruiterReplyDbContext _db;
    private readonly IPasswordHashService _passwordHashService;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IGoogleAuthService _googleAuthService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuthController> _logger;
    private readonly IAntiforgery? _antiforgery;
    private readonly ICognitoBffService? _cognitoBff;
    private readonly IBffSessionStore? _bffSessions;
    private readonly TimeProvider _timeProvider;

    public AuthController(
        RecruiterReplyDbContext db,
        IPasswordHashService passwordHashService,
        IJwtTokenService jwtTokenService,
        IGoogleAuthService googleAuthService,
        IConfiguration configuration,
        ILogger<AuthController> logger,
        IAntiforgery? antiforgery = null,
        ICognitoBffService? cognitoBff = null,
        IBffSessionStore? bffSessions = null,
        TimeProvider? timeProvider = null)
    {
        _db = db;
        _passwordHashService = passwordHashService;
        _jwtTokenService = jwtTokenService;
        _googleAuthService = googleAuthService;
        _configuration = configuration;
        _logger = logger;
        _antiforgery = antiforgery;
        _cognitoBff = cognitoBff;
        _bffSessions = bffSessions;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register([FromBody] AuthRegisterRequest request, CancellationToken ct)
    {
        if (!IsLegacyAuthEnabled()) return StatusCode(StatusCodes.Status410Gone, new { error = "Password authentication has been retired." });
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { error = "Email and password are required." });
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var exists = await _db.Users.AnyAsync(u => u.Email == normalizedEmail, ct);
        if (exists)
        {
            return Conflict(new { error = "A user with this email already exists." });
        }

        var (firstName, lastName) = SplitName(request.Name);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = normalizedEmail,
            PasswordHash = _passwordHashService.HashPassword(request.Password),
            FirstName = firstName,
            LastName = lastName,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
            LastLogin = now
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);

        return Ok(CreateAuthResponse(user));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] AuthLoginRequest request, CancellationToken ct)
    {
        if (!IsLegacyAuthEnabled()) return StatusCode(StatusCodes.Status410Gone, new { error = "Password authentication has been retired." });
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { error = "Email and password are required." });
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail && u.IsActive, ct);
        if (user is null || !_passwordHashService.VerifyPassword(request.Password, user.PasswordHash))
        {
            return Unauthorized(new { error = "Invalid email or password." });
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        user.LastLogin = now;
        user.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        return Ok(CreateAuthResponse(user));
    }

    [HttpGet("google/start")]
    [AllowAnonymous]
    public IActionResult GoogleStart()
    {
        if (!IsLegacyGoogleAuthEnabled()) return StatusCode(StatusCodes.Status410Gone, new { error = "Google JWT authentication has been retired." });
        try
        {
            var redirectUrl = _googleAuthService.BuildAuthorizationUrl();
            return Ok(new { redirectUrl });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to build Google authorization URL");
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("google/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> GoogleCallback([FromQuery] string? code, CancellationToken ct, [FromQuery] string? error = null)
    {
        if (!IsLegacyGoogleAuthEnabled()) return StatusCode(StatusCodes.Status410Gone, new { error = "Google JWT authentication has been retired." });
        var frontendBase = GetFrontendBaseUrl();
        if (frontendBase is null)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = "Google login callback is not configured." });
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            _logger.LogWarning(
                "Google OAuth callback missing code. Google error: {GoogleError}",
                error?.Replace("\r", "").Replace("\n", "") ?? "(none)");
            return Redirect($"{frontendBase}/login?error=google_auth_failed");
        }

        try
        {
            var result = await _googleAuthService.ExchangeCodeForTokenAsync(code, ct);
            return Redirect($"{frontendBase}/auth/google/callback?token={Uri.EscapeDataString(result.Token)}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Google OAuth callback failed");
            return Redirect($"{frontendBase}/login?error=google_auth_failed");
        }
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var userId = User.GetRequiredUserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && u.IsActive, ct);
        if (user is null)
        {
            return NotFound(new { error = "User not found." });
        }

        return Ok(ToUserDto(user));
    }

    [HttpGet("cognito/start")]
    [AllowAnonymous]
    public IActionResult CognitoStart([FromQuery] string? provider = null)
    {
        if (!string.IsNullOrWhiteSpace(provider) && !string.Equals(provider, "Google", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Unsupported identity provider." });
        if (_cognitoBff is null) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        try { return Ok(new CognitoLoginRequest(_cognitoBff.BeginLogin(HttpContext, provider))); }
        catch (InvalidOperationException ex) { _logger.LogWarning(ex, "Cognito BFF is unavailable"); return StatusCode(503); }
    }

    [HttpPost("cognito/link/start")]
    [Authorize]
    public IActionResult CognitoLinkStart([FromQuery] bool replaceExisting = false)
    {
        if (_cognitoBff is null) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        try
        {
            var userId = User.GetRequiredUserId();
            if (!HasRecentAuthentication())
                return StatusCode(StatusCodes.Status401Unauthorized, new { error = "Recent authentication is required before linking an identity." });
            return Ok(new CognitoLoginRequest(_cognitoBff.BeginLogin(HttpContext, "Google", userId, replaceExisting)));
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Cognito identity linking is unavailable");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpGet("cognito/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> CognitoCallback([FromQuery] string? code, [FromQuery] string? state, CancellationToken ct)
    {
        if (_cognitoBff is null || _bffSessions is null) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var frontendBase = GetFrontendBaseUrl();
        if (frontendBase is null) return StatusCode(StatusCodes.Status500InternalServerError);
        try
        {
            var tokens = await _cognitoBff.CompleteLoginAsync(HttpContext, code ?? string.Empty, state ?? string.Empty, ct);
            var now = _timeProvider.GetUtcNow();
            UserEntity? user;
            UserIdentityEntity? identity;
            if (tokens.LinkUserId is Guid linkUserId)
            {
                var authenticatedUserId = User.GetRequiredUserId();
                if (authenticatedUserId != linkUserId || !HasRecentAuthentication()
                    || tokens.Identity.Issuer != _configuration["CognitoBff:Issuer"]
                    || !AuthenticationFreshness.IsRecent(tokens.Identity.AuthenticatedAt, now))
                    throw new InvalidOperationException("Cognito account linking authorization changed.");
                user = await _db.Users.FirstOrDefaultAsync(candidate => candidate.Id == linkUserId && candidate.IsActive, ct)
                    ?? throw new InvalidOperationException("The account to link is unavailable.");
                identity = await _db.UserIdentities.FirstOrDefaultAsync(candidate =>
                    candidate.Provider == "cognito" && candidate.Subject == tokens.Identity.Subject, ct);
                if (identity is not null && identity.UserId != user.Id)
                    throw new InvalidOperationException("Cognito identity is already linked to another account.");
                var legacyOwner = await _db.Users.FirstOrDefaultAsync(candidate =>
                    candidate.AuthProvider == "cognito" && candidate.ProviderUserId == tokens.Identity.Subject, ct);
                if (legacyOwner is not null && legacyOwner.Id != user.Id)
                    throw new InvalidOperationException("Cognito identity is already linked to another account.");
                var existingTargetIdentity = await _db.UserIdentities.FirstOrDefaultAsync(candidate =>
                    candidate.UserId == user.Id && candidate.Provider == "cognito", ct);
                var previousSubject = existingTargetIdentity?.Subject
                    ?? (user.AuthProvider == "cognito" ? user.ProviderUserId : null);
                if (!string.IsNullOrWhiteSpace(previousSubject) && previousSubject != tokens.Identity.Subject
                    && !tokens.ReplaceExistingIdentity)
                    throw new InvalidOperationException("The account is already linked to a different Cognito identity.");
                identity ??= existingTargetIdentity;
                if (identity is null)
                {
                    identity = new UserIdentityEntity
                    {
                        Id = Guid.NewGuid(), UserId = user.Id, Provider = "cognito",
                        Subject = tokens.Identity.Subject, Email = tokens.Identity.Email,
                        CreatedAt = now.UtcDateTime, LastUsedAt = now.UtcDateTime
                    };
                    _db.UserIdentities.Add(identity);
                }
                else
                {
                    identity.Email = tokens.Identity.Email;
                    identity.Subject = tokens.Identity.Subject;
                    identity.LastUsedAt = now.UtcDateTime;
                }
                // Keep the legacy compatibility pointer consistent with the canonical
                // mapping. Both writes commit in the same SaveChanges transaction.
                if (user.AuthProvider == "cognito")
                    user.ProviderUserId = tokens.Identity.Subject;
                if (!string.IsNullOrWhiteSpace(previousSubject) && previousSubject != tokens.Identity.Subject)
                {
                    _logger.LogInformation(
                        "Cognito identity replaced for user {UserId}; previous identity {PreviousIdentity}, new identity {NewIdentity}",
                        user.Id, IdentityFingerprint(previousSubject), IdentityFingerprint(tokens.Identity.Subject));
                }
            }
            else
            {
                identity = await _db.UserIdentities.FirstOrDefaultAsync(candidate =>
                    candidate.Provider == "cognito" && candidate.Subject == tokens.Identity.Subject, ct);
                user = identity is null
                    ? await _db.Users.FirstOrDefaultAsync(candidate =>
                        candidate.AuthProvider == "cognito" && candidate.ProviderUserId == tokens.Identity.Subject, ct)
                    : await _db.Users.FirstOrDefaultAsync(candidate => candidate.Id == identity.UserId, ct);
                // A canonical mapping supersedes the legacy pointer. Never resurrect
                // a displaced subject, including records replaced before this fix.
                if (identity is null && user is not null &&
                    await _db.UserIdentities.AnyAsync(candidate =>
                        candidate.UserId == user.Id && candidate.Provider == "cognito", ct))
                    throw new InvalidOperationException("Cognito identity is no longer linked to this account.");
                if (user is null)
                {
                    if (await _db.Users.AnyAsync(candidate => candidate.Email == tokens.Identity.Email, ct))
                        throw new InvalidOperationException("Cognito account requires explicit account linking.");
                    user = new UserEntity
                    {
                        Id = Guid.NewGuid(), Email = tokens.Identity.Email, PasswordHash = string.Empty,
                        FirstName = tokens.Identity.FirstName, LastName = tokens.Identity.LastName,
                        AuthProvider = "cognito", ProviderUserId = tokens.Identity.Subject, IsActive = true,
                        CreatedAt = now.UtcDateTime, UpdatedAt = now.UtcDateTime, LastLogin = now.UtcDateTime
                    };
                    _db.Users.Add(user);
                }
                else if (!user.IsActive) throw new InvalidOperationException("Account is inactive.");
                if (identity is null)
                {
                    identity = new UserIdentityEntity
                    {
                        Id = Guid.NewGuid(), UserId = user.Id, Provider = "cognito",
                        Subject = tokens.Identity.Subject, Email = tokens.Identity.Email,
                        CreatedAt = now.UtcDateTime, LastUsedAt = now.UtcDateTime
                    };
                    _db.UserIdentities.Add(identity);
                }
                else
                {
                    identity.Email = tokens.Identity.Email;
                    identity.LastUsedAt = now.UtcDateTime;
                }
            }
            if (user is null) throw new InvalidOperationException("Cognito account could not be resolved.");
            user.LastLogin = now.UtcDateTime;
            user.UpdatedAt = now.UtcDateTime;
            await _db.SaveChangesAsync(ct);

            var sessionId = await _bffSessions.CreateAsync(new BffSession(user.Id, tokens.Identity.Subject,
                tokens.Identity.Issuer ?? _configuration["CognitoBff:Issuer"] ?? string.Empty, _configuration["CognitoBff:ClientId"] ?? string.Empty,
                tokens.Scope, now, now, now.AddMinutes(30), now.AddHours(8), tokens.AccessToken, tokens.RefreshToken,
                tokens.Identity.Issuer == _configuration["CognitoBff:Issuer"]
                    ? tokens.Identity.AuthenticatedAt : null), ct);
            Response.Cookies.Append(BffSessionAuthenticationHandler.CookieName, sessionId, new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromHours(8)
            });
            return Redirect($"{frontendBase}/dashboard");
        }
        catch (Exception ex) when (ex is InvalidOperationException or SecurityTokenException or HttpRequestException)
        {
            _logger.LogWarning(ex, "Cognito BFF callback failed");
            var failurePath = User.Identity?.IsAuthenticated == true
                ? "/profile?error=cognito_link_failed"
                : "/login?error=cognito_auth_failed";
            return Redirect($"{frontendBase}{failurePath}");
        }
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var sessionId = Request.Cookies[BffSessionAuthenticationHandler.CookieName];
        if (_bffSessions is not null && !string.IsNullOrWhiteSpace(sessionId))
            await _bffSessions.RevokeAsync(sessionId, ct);
        var cookieOptions = new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        };

        // Application logout must not clear the independent Dev/Test perimeter
        // session (rr_session). The edge gateway owns that cookie and its own
        // explicit /_auth/logout operation.
        Response.Cookies.Delete("__Host-rr_session", cookieOptions);

        return NoContent();
    }

    [HttpGet("csrf")]
    [AllowAnonymous]
    public IActionResult Csrf()
    {
        if (_antiforgery is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var tokens = _antiforgery.GetAndStoreTokens(HttpContext);
        return Ok(new { token = tokens.RequestToken });
    }

    private AuthResponse CreateAuthResponse(UserEntity user)
    {
        return new AuthResponse
        {
            Token = _jwtTokenService.GenerateToken(user),
            User = ToUserDto(user)
        };
    }

    private static AuthUserDto ToUserDto(UserEntity user)
    {
        return new AuthUserDto
        {
            Id = user.Id,
            Email = user.Email,
            Name = $"{user.FirstName} {user.LastName}".Trim(),
            CreatedAt = user.CreatedAt
        };
    }

    private static (string? firstName, string? lastName) SplitName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return (null, null);
        }

        var parts = name.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 1
            ? (parts[0], null)
            : (parts[0], parts[1]);
    }

    private string? GetFrontendBaseUrl()
    {
        var frontendBase = _configuration["Frontend:BaseUrl"];
        if (string.IsNullOrWhiteSpace(frontendBase)
            || !Uri.TryCreate(frontendBase, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            _logger.LogError("Frontend:BaseUrl must be configured as an absolute HTTP or HTTPS URL for Google login.");
            return null;
        }

        return frontendBase.TrimEnd('/');
    }

    private bool HasRecentAuthentication()
    {
        if (User.Identity?.AuthenticationType != BffSessionAuthenticationHandler.SchemeName
            || string.IsNullOrWhiteSpace(_configuration["CognitoBff:Issuer"])
            || User.FindFirst("cognito_issuer")?.Value != _configuration["CognitoBff:Issuer"])
            return false;
        var now = _timeProvider.GetUtcNow();
        return AuthenticationFreshness.IsRecent(
            AuthenticationFreshness.ReadSignedAuthTime(User.FindFirst("auth_time")?.Value, now), now);
    }

    private static string IdentityFingerprint(string subject)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)))[..16];

    private bool IsLegacyAuthEnabled() => _configuration.GetValue("LegacyAuth:Enabled", true);

    // The legacy Google flow returns an API token in a frontend URL. Once Google sign-in
    // works through the Cognito BFF it stays retired, whatever LegacyAuth:Enabled says.
    private bool IsLegacyGoogleAuthEnabled() => IsLegacyAuthEnabled()
        && _configuration.GetSection("CognitoBff").Get<CognitoBffOptions>() is not { IsReady: true };
}
