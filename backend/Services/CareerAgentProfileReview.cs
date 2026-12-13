using System.Globalization;
using RecruiterReply.Entities;
using RecruiterReply.Models;

namespace RecruiterReply.Services;

/// <summary>
/// Checks a candidate's own data before any application uses it. The employment rules are the
/// server-side counterpart of frontend/src/utils/applicationProofReview.ts; keep them in step.
/// A finding is a request to the candidate, never a score or a judgement of eligibility.
/// </summary>
public static class CareerAgentProfileReview
{
    private const int GapMonths = 6;
    /// <summary>Older confirmations are asked for again; the details are not assumed wrong.</summary>
    private static readonly TimeSpan ContactConfirmationLifetime = TimeSpan.FromDays(180);

    public static IReadOnlyList<CareerAgentFinding> Review(
        CareerAgentProfileEntity profile,
        IReadOnlyList<CareerAgentEmployment> employment,
        IReadOnlyList<CareerAgentQualification> qualifications,
        DateTime utcNow)
    {
        var findings = new List<CareerAgentFinding>();

        if (string.IsNullOrWhiteSpace(profile.ContactEmail)
            || profile.ContactConfirmedAt is not { } confirmedAt
            || utcNow - confirmedAt > ContactConfirmationLifetime)
        {
            findings.Add(new(CareerAgentFindingCodes.ContactReview, true, []));
        }

        AddEmploymentFindings(findings, employment, profile.GapReviewed, utcNow);

        var unproven = Positions(qualifications, q =>
            !q.Confirmed || string.IsNullOrWhiteSpace(q.Name) || string.IsNullOrWhiteSpace(q.Evidence));
        if (unproven.Count > 0)
        {
            findings.Add(new(CareerAgentFindingCodes.ClaimEvidence, true, unproven));
        }

        return findings;
    }

    private static void AddEmploymentFindings(
        List<CareerAgentFinding> findings, IReadOnlyList<CareerAgentEmployment> employment, bool gapReviewed, DateTime utcNow)
    {
        var asOf = utcNow.Year * 12 + utcNow.Month - 1;
        var spans = new List<(int Start, int End)>();
        var badDates = new List<int>();

        for (var i = 0; i < employment.Count; i++)
        {
            var role = employment[i];
            var hasEnd = !string.IsNullOrWhiteSpace(role.End);
            var start = MonthNumber(role.Start);
            var end = role.Current && !hasEnd ? asOf : MonthNumber(role.End);

            if (start is { } s && end is { } e && s <= e && e <= asOf && !(role.Current && hasEnd))
            {
                spans.Add((s, e));
            }
            else
            {
                badDates.Add(i);
            }
        }

        if (badDates.Count > 0)
        {
            findings.Add(new(CareerAgentFindingCodes.EmploymentDates, true, badDates));
        }

        var missingDetails = Positions(employment, r =>
            string.IsNullOrWhiteSpace(r.Employer) || string.IsNullOrWhiteSpace(r.Title));
        if (missingDetails.Count > 0)
        {
            findings.Add(new(CareerAgentFindingCodes.EmploymentDetails, true, missingDetails));
        }

        // Incomplete dates may cover an apparent gap, so ask for those first. A gap never blocks:
        // the candidate acknowledges it, and no reason is requested or stored.
        if (badDates.Count == 0 && !gapReviewed && HasGap(spans, asOf))
        {
            findings.Add(new(CareerAgentFindingCodes.EmploymentGap, false, []));
        }
    }

    private static bool HasGap(List<(int Start, int End)> spans, int asOf)
    {
        if (spans.Count == 0)
        {
            return false;
        }

        spans.Sort();
        var latest = spans[0].End;
        foreach (var (start, end) in spans)
        {
            if (start - latest - 1 >= GapMonths)
            {
                return true;
            }

            latest = Math.Max(latest, end);
        }

        return asOf - latest >= GapMonths;
    }

    private static int? MonthNumber(string? month) =>
        DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.Year * 12 + date.Month - 1
            : null;

    private static List<int> Positions<T>(IReadOnlyList<T> items, Func<T, bool> matches) =>
        Enumerable.Range(0, items.Count).Where(i => matches(items[i])).ToList();
}
