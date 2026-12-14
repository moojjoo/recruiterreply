using System.Net.Mail;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RecruiterReply.Entities;
using RecruiterReply.Extensions;
using RecruiterReply.Middleware;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Services;

namespace RecruiterReply.Controllers;

[ApiController]
[Route("api/career-agent/profile")]
[Authorize]
[RequireCareerAgentEnabled]
public class CareerAgentProfileController : ControllerBase
{
    private const int MaxEntries = 50;
    private const int MaxNameLength = 200;
    private const int MaxEvidenceLength = 1000;
    private const int MaxMonthLength = 10;

    private readonly ICareerAgentAccessService _access;
    private readonly ICareerAgentProfileRepository _repository;
    private readonly TimeProvider _timeProvider;

    public CareerAgentProfileController(
        ICareerAgentAccessService access, ICareerAgentProfileRepository repository, TimeProvider timeProvider)
    {
        _access = access;
        _repository = repository;
        _timeProvider = timeProvider;
    }

    [HttpGet]
    public async Task<ActionResult<CareerAgentProfileResponse>> Get(CancellationToken ct)
    {
        var userId = User.GetRequiredUserId();
        var profile = await _repository.GetAsync(userId, ct);
        return Ok(ToResponse(profile, await _access.IsEntitledAsync(userId, ct)));
    }

    [HttpPut]
    public async Task<ActionResult<CareerAgentProfileResponse>> Put(
        [FromBody] SaveCareerAgentProfileRequest request, CancellationToken ct)
    {
        var userId = User.GetRequiredUserId();
        if (!await _access.IsEntitledAsync(userId, ct))
        {
            // Not the usual 402 with upgradeRequired: no plan on sale includes Career Agent yet.
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Career Agent is not available on your account." });
        }

        var error = Validate(request);
        if (error is not null)
        {
            return BadRequest(new { error });
        }

        var now = UtcNow();
        var profile = await _repository.GetAsync(userId, ct)
            ?? new CareerAgentProfileEntity { Id = Guid.NewGuid(), UserId = userId, CreatedAt = now };

        if (profile.ConsentVersion != CareerAgentConsent.CurrentVersion)
        {
            profile.ConsentVersion = CareerAgentConsent.CurrentVersion;
            profile.ConsentedAt = now;
        }

        var email = Clean(request.ContactEmail);
        var phone = Clean(request.ContactPhone);
        if (request.ContactConfirmed)
        {
            profile.ContactConfirmedAt = now;
        }
        else if (email != profile.ContactEmail || phone != profile.ContactPhone)
        {
            profile.ContactConfirmedAt = null;
        }

        profile.ContactEmail = email;
        profile.ContactPhone = phone;
        profile.Employment = JsonSerializer.Serialize(request.Employment.Select(role => new CareerAgentEmployment
        {
            Employer = Clean(role.Employer),
            Title = Clean(role.Title),
            Start = Clean(role.Start),
            End = Clean(role.End),
            Current = role.Current,
        }));
        profile.Qualifications = JsonSerializer.Serialize(request.Qualifications.Select(item => new CareerAgentQualification
        {
            Name = Clean(item.Name),
            Evidence = Clean(item.Evidence),
            Confirmed = item.Confirmed,
        }));
        profile.GapReviewed = request.GapReviewed;
        profile.UpdatedAt = now;

        await _repository.SaveAsync(profile, ct);
        return Ok(ToResponse(profile, entitled: true));
    }

    /// <summary>Withdraws consent and deletes the data. Works without an entitlement.</summary>
    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken ct)
    {
        await _repository.DeleteAsync(User.GetRequiredUserId(), ct);
        return NoContent();
    }

    // Only rejects what cannot be stored. Wrong or missing dates and unproven claims are saved and
    // returned as findings, so a candidate can keep an unfinished profile.
    private static string? Validate(SaveCareerAgentProfileRequest request)
    {
        if (request.AcceptedConsentVersion != CareerAgentConsent.CurrentVersion)
            return $"Consent version {CareerAgentConsent.CurrentVersion} must be accepted before a profile is saved";
        if (Clean(request.ContactEmail) is { } email
            && (email.Length > 255 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email))
            return "contactEmail must be a valid email address";
        if (request.ContactPhone?.Trim().Length > 40)
            return "contactPhone must be 40 characters or fewer";
        if (request.Employment is null || request.Employment.Count > MaxEntries || request.Employment.Any(r => r is null)
            || request.Qualifications is null || request.Qualifications.Count > MaxEntries || request.Qualifications.Any(q => q is null))
            return $"employment and qualifications must each be a list of at most {MaxEntries} entries";
        if (request.Employment.Any(r => r.Employer?.Trim().Length > MaxNameLength || r.Title?.Trim().Length > MaxNameLength)
            || request.Qualifications.Any(q => q.Name?.Trim().Length > MaxNameLength))
            return $"Names and titles must be {MaxNameLength} characters or fewer";
        if (request.Employment.Any(r => r.Start?.Trim().Length > MaxMonthLength || r.End?.Trim().Length > MaxMonthLength))
            return "Employment dates must be in YYYY-MM format";
        if (request.Qualifications.Any(q => q.Evidence?.Trim().Length > MaxEvidenceLength))
            return $"evidence must be {MaxEvidenceLength} characters or fewer";
        return null;
    }

    private CareerAgentProfileResponse ToResponse(CareerAgentProfileEntity? profile, bool entitled)
    {
        if (profile is null)
        {
            return new CareerAgentProfileResponse { Entitled = entitled };
        }

        var employment = JsonSerializer.Deserialize<List<CareerAgentEmployment>>(profile.Employment) ?? [];
        var qualifications = JsonSerializer.Deserialize<List<CareerAgentQualification>>(profile.Qualifications) ?? [];
        return new CareerAgentProfileResponse
        {
            Entitled = entitled,
            Profile = new CareerAgentProfileDto
            {
                ConsentVersion = profile.ConsentVersion,
                ConsentedAt = profile.ConsentedAt,
                ContactEmail = profile.ContactEmail,
                ContactPhone = profile.ContactPhone,
                ContactConfirmedAt = profile.ContactConfirmedAt,
                Employment = employment,
                Qualifications = qualifications,
                GapReviewed = profile.GapReviewed,
                UpdatedAt = profile.UpdatedAt,
                Findings = CareerAgentProfileReview.Review(profile, employment, qualifications, UtcNow()),
            },
        };
    }

    private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
