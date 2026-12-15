using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RecruiterReply.Data;

#nullable disable
namespace RecruiterReply.Migrations;

/// <summary>
/// Additive per-call model token and cost record for AI cost and margin by plan (#655).
/// Holds no prompt, response or user-entered content.
/// </summary>
[DbContext(typeof(RecruiterReplyDbContext))]
[Migration("20261214210000_AddAiUsageCosts")]
public partial class AddAiUsageCosts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE ai_usage_costs (
                id uuid PRIMARY KEY,
                occurred_at timestamp with time zone NOT NULL,
                user_id uuid NULL,
                plan text NOT NULL,
                feature text NOT NULL,
                model text NOT NULL,
                input_tokens integer NOT NULL CHECK (input_tokens >= 0),
                output_tokens integer NOT NULL CHECK (output_tokens >= 0),
                cost_micro_usd bigint NULL CHECK (cost_micro_usd IS NULL OR cost_micro_usd >= 0),
                price_version text NOT NULL
            );
            CREATE INDEX ix_ai_usage_costs_occurred ON ai_usage_costs (occurred_at);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("ai_usage_costs");
    }
}
