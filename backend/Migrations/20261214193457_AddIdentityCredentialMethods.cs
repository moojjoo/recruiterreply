using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RecruiterReply.Migrations
{
    /// <inheritdoc />
    public partial class AddIdentityCredentialMethods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "method",
                table: "user_identities",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "revoked_at",
                table: "user_identities",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_identities_user_id_provider_method_active",
                table: "user_identities",
                columns: new[] { "user_id", "provider", "method" },
                unique: true,
                filter: "method IS NOT NULL AND revoked_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_user_identities_user_id_provider_unclassified",
                table: "user_identities",
                columns: new[] { "user_id", "provider" },
                unique: true,
                filter: "method IS NULL AND revoked_at IS NULL");

            // Additive: existing rows keep method = NULL and stay one per profile. The old
            // one-identity-per-profile index is removed last, after its replacements exist.
            migrationBuilder.DropIndex(
                name: "IX_user_identities_user_id_provider",
                table: "user_identities");
        }

        /// <inheritdoc />
        // Down fails if any profile has more than one identity row. Do not run it on a
        // persistent database without separate approval (docs/DATABASE_MIGRATION_POLICY.md).
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_user_identities_user_id_provider_method_active",
                table: "user_identities");

            migrationBuilder.DropIndex(
                name: "IX_user_identities_user_id_provider_unclassified",
                table: "user_identities");

            migrationBuilder.DropColumn(
                name: "method",
                table: "user_identities");

            migrationBuilder.DropColumn(
                name: "revoked_at",
                table: "user_identities");

            migrationBuilder.CreateIndex(
                name: "IX_user_identities_user_id_provider",
                table: "user_identities",
                columns: new[] { "user_id", "provider" },
                unique: true);
        }
    }
}
