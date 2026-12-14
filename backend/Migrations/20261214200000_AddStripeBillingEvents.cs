using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RecruiterReply.Data;

#nullable disable
namespace RecruiterReply.Migrations;

/// <summary>
/// Additive ledger of reconciled Stripe billing facts (#655, #516). No customer identifiers,
/// emails, payment methods or raw webhook payloads are stored.
/// </summary>
[DbContext(typeof(RecruiterReplyDbContext))]
[Migration("20261214200000_AddStripeBillingEvents")]
public partial class AddStripeBillingEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE stripe_billing_events (
                stripe_event_id text PRIMARY KEY,
                event_type text NOT NULL,
                livemode boolean NOT NULL,
                occurred_at timestamp with time zone NOT NULL,
                received_at timestamp with time zone NOT NULL DEFAULT now(),
                fact_type text NOT NULL CHECK (fact_type IN ('subscription_state', 'invoice_paid', 'invoice_payment_failed', 'refund')),
                object_id text NOT NULL,
                subscription_id text NULL,
                subscription_status text NULL,
                plan text NULL,
                currency varchar(3) NULL,
                amount_minor bigint NULL CHECK (amount_minor IS NULL OR amount_minor >= 0),
                contracted_monthly_minor bigint NULL CHECK (contracted_monthly_minor IS NULL OR contracted_monthly_minor >= 0)
            );
            CREATE UNIQUE INDEX ux_stripe_billing_events_money_object
                ON stripe_billing_events (fact_type, object_id)
                WHERE fact_type IN ('invoice_paid', 'refund');
            CREATE INDEX ix_stripe_billing_events_mode_occurred
                ON stripe_billing_events (livemode, occurred_at);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("stripe_billing_events");
    }
}
