using RecruiterReply.Entities;
using RecruiterReply.Models;
using RecruiterReply.Services;

namespace RecruiterReply.Tests.Services;

// The employment cases mirror frontend/src/utils/applicationProofReview.test.mjs.
public class CareerAgentProfileReviewTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

    private static IReadOnlyList<CareerAgentFinding> Review(
        CareerAgentEmployment[]? employment = null,
        CareerAgentQualification[]? qualifications = null,
        bool gapReviewed = false,
        string? email = "candidate@example.invalid",
        int contactConfirmedDaysAgo = 0) =>
        CareerAgentProfileReview.Review(
            new CareerAgentProfileEntity
            {
                ContactEmail = email,
                ContactConfirmedAt = contactConfirmedDaysAgo < 0 ? null : Now.AddDays(-contactConfirmedDaysAgo),
                GapReviewed = gapReviewed,
            },
            employment ?? [Role("2024-02", current: true)],
            qualifications ?? [new() { Name = "Example skill", Evidence = "Example project", Confirmed = true }],
            Now);

    private static CareerAgentEmployment Role(string? start, string? end = null, bool current = false) =>
        new() { Employer = "Example Harbor", Title = "Analyst", Start = start, End = end, Current = current };

    [Fact]
    public void CompleteProfile_HasNoFindings() => Assert.Empty(Review());

    [Fact]
    public void EmptyWorkHistory_IsNotAFinding() => Assert.Empty(Review(employment: [], qualifications: []));

    [Theory]
    [InlineData("candidate@example.invalid", 180, false)]
    [InlineData("candidate@example.invalid", 181, true)]
    [InlineData("candidate@example.invalid", -1, true)]
    [InlineData(null, 0, true)]
    public void Contact_NeedsReviewWhenMissingUnconfirmedOrOld(string? email, int confirmedDaysAgo, bool expected)
    {
        var findings = Review(email: email, contactConfirmedDaysAgo: confirmedDaysAgo);

        Assert.Equal(expected, findings.Any(f => f.Code == CareerAgentFindingCodes.ContactReview && f.Blocking));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("2026-13", null, true)]
    [InlineData("2022", "2023", false)]
    [InlineData("2026-09", "2026-02", false)]
    [InlineData("2027-01", null, true)]
    [InlineData("2024-01", "2027-01", false)]
    [InlineData("2024-01", "2026-12", true)]
    [InlineData("2024-01", null, false)]
    [InlineData(null, "2024-01", false)]
    public void ReversedIncompleteImpossibleOrFutureDates_Block(string? start, string? end, bool current)
    {
        var finding = Assert.Single(Review([Role("2020-01", "2026-12"), Role(start, end, current)]));

        Assert.Equal(CareerAgentFindingCodes.EmploymentDates, finding.Code);
        Assert.True(finding.Blocking);
        Assert.Equal([1], finding.Entries);
    }

    [Fact]
    public void DatesWithoutAnEmployerOrTitle_Block()
    {
        var orphan = Role("2024-02", current: true);
        orphan.Employer = null;

        var finding = Assert.Single(Review([orphan]));

        Assert.Equal(CareerAgentFindingCodes.EmploymentDetails, finding.Code);
        Assert.True(finding.Blocking);
        Assert.Equal([0], finding.Entries);
    }

    [Fact]
    public void Gap_AsksForAcknowledgementAndNeverBlocks()
    {
        CareerAgentEmployment[] employment = [Role("2024-08", current: true), Role("2020-01", "2024-01")];

        var finding = Assert.Single(Review(employment));

        Assert.Equal(CareerAgentFindingCodes.EmploymentGap, finding.Code);
        Assert.False(finding.Blocking);
        Assert.Empty(Review(employment, gapReviewed: true));
    }

    [Theory]
    [InlineData("2026-06", true)]
    [InlineData("2026-07", false)]
    public void RecentGap_StartsAtSixMonths(string lastMonth, bool expected) =>
        Assert.Equal(expected, Review([Role("2025-01", lastMonth)]).Any(f => f.Code == CareerAgentFindingCodes.EmploymentGap));

    [Fact]
    public void OverlappingOrAdjacentRoles_AreNotGaps() => Assert.Empty(Review(
        [Role("2026-04", current: true), Role("2025-10", "2026-01"), Role("2025-02", "2026-03")]));

    [Fact]
    public void IncompleteDates_AreAskedForBeforeAnyGap()
    {
        var findings = Review([Role("2020-01", "2020-06"), Role("2024-07")]);

        Assert.Equal([CareerAgentFindingCodes.EmploymentDates], findings.Select(f => f.Code));
    }

    [Theory]
    [InlineData("Example skill", "Example project", false)]
    [InlineData("Example skill", " ", true)]
    [InlineData(null, "Example project", true)]
    public void UnverifiedOrUnsupportedQualification_Blocks(string? name, string? evidence, bool confirmed)
    {
        var finding = Assert.Single(Review(qualifications:
        [
            new() { Name = "Proven", Evidence = "Example project", Confirmed = true },
            new() { Name = name, Evidence = evidence, Confirmed = confirmed },
        ]));

        Assert.Equal(CareerAgentFindingCodes.ClaimEvidence, finding.Code);
        Assert.True(finding.Blocking);
        Assert.Equal([1], finding.Entries);
    }
}
