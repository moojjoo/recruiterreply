"""Require the PostgreSQL regression cases by name, including when VSTest exits zero."""
import sys
import xml.etree.ElementTree as ET

REQUIRED = {
    "BillingWebhookPostgresTests.DuplicateAndConcurrentDeliveriesAreCountedOnce",
    "StripeBillingLedgerPostgresTests.ReplayedUpdatePreservesRecoveryAndCannotOverwriteConcurrentCancellation",
    "StripeBillingLedgerPostgresTests.DuplicateConcurrentBackfilledAndOutOfOrderDeliveriesReconcileOnce",
    "StripeBillingLedgerPostgresTests.AiUsageIsRecordedWithPlanAndAggregatedByMonth",
    "StripeBillingLedgerPostgresTests.PaidInvoiceStoresTaxAndFillsStripeFeeOnRedelivery",
    "IdentityLinkPostgresTests.MigrationPreservesLegacyRowsAndEnforcesConstraints",
    "IdentityLinkPostgresTests.ConcurrentLinksForTheSameMethodCommitAtMostOne",
    "IdentityLinkPostgresTests.ConcurrentClaimsOfOneSubjectByTwoProfilesCommitAtMostOne",
    "IdentityLinkPostgresTests.FailedCommitRollsBackTheReplacement",
    "CareerAgentProfilePostgresTests.MigrationRoundTripConstraintsAndRollbackWorkOnPostgres",
}

passed = set()
for result in ET.parse(sys.argv[1]).findall("./{*}Results/{*}UnitTestResult"):
    name = result.attrib["testName"].removeprefix("RecruiterReply.Tests.Integration.")
    if result.attrib["outcome"] != "Passed":
        sys.exit(f"PostgreSQL case did not pass: {name}")
    passed.add(name)

if missing := REQUIRED - passed:
    sys.exit(f"Missing required PostgreSQL tests: {', '.join(sorted(missing))}")
print(f"Verified all {len(REQUIRED)} required PostgreSQL cases.")
