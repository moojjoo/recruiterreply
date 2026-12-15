using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RecruiterReply.Data;

#nullable disable
namespace RecruiterReply.Migrations;

/// <summary>
/// Additive: Stripe processing fee and included tax for paid invoices, so contribution margin can be
/// computed (#655). Existing rows keep null, which reports as unknown until a Stripe sync fills them.
/// </summary>
[DbContext(typeof(RecruiterReplyDbContext))]
[Migration("20261215180000_AddStripeBillingFeesAndTax")]
public partial class AddStripeBillingFeesAndTax : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE stripe_billing_events
                ADD COLUMN fee_minor bigint NULL CHECK (fee_minor IS NULL OR fee_minor >= 0),
                ADD COLUMN tax_minor bigint NULL CHECK (tax_minor IS NULL OR tax_minor >= 0);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE stripe_billing_events DROP COLUMN fee_minor, DROP COLUMN tax_minor;
            """);
    }
}
