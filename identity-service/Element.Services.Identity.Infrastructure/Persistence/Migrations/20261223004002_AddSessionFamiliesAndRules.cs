using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Element.Services.Identity.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Refresh token families (reuse of any replaced token is noticed), the marks owed to the gateway for ended
    /// sessions, and rules of the domain as check constraints.
    /// </summary>
    public partial class AddSessionFamiliesAndRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ALTER TABLE waits for everybody who is reading the table, and every later reader waits behind it: behind
            // a backup nobody could sign in or use a key. Give up after two seconds; the start tries again.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '2s';");

            migrationBuilder.AddColumn<string>(
                name: "FamilyHash",
                table: "UserSessions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EndedSessions",
                columns: table => new
                {
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EndedSessions", x => x.SessionId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_FamilyHash",
                table: "UserSessions",
                column: "FamilyHash",
                unique: true);

            // The checks hold for every row written from now on. NOT VALID leaves the rows that are already there
            // unread: the migration neither fails on one from before these rules nor keeps the table locked for a scan.
            AddRule(migrationBuilder, "AccountErasures", "CK_AccountErasures_FollowUpSentAt", "\"FollowUpSentAt\" >= \"DeletedAt\"");
            AddRule(migrationBuilder, "ApiKeys", "CK_ApiKeys_KeyHash", "NOT \"IsActive\" OR \"KeyHash\" ~ '^[0-9a-f]{64}$'");
            AddRule(migrationBuilder, "ApiKeys", "CK_ApiKeys_RateLimitTps", "NOT \"IsActive\" OR \"RateLimitTps\" BETWEEN 1 AND 10");
            AddRule(migrationBuilder, "UserSessions", "CK_UserSessions_ExpiresAt", "\"ExpiresAt\" <= \"LatestEndAt\"");
            AddRule(migrationBuilder, "UserSessions", "CK_UserSessions_TokenHash", "\"TokenHash\" ~ '^[0-9a-f]{64}$'");
            AddRule(migrationBuilder, "WebhookSubscriptions", "CK_WebhookSubscriptions_Events", "btrim(\"Events\") <> ''");
            AddRule(migrationBuilder, "WebhookSubscriptions", "CK_WebhookSubscriptions_Secret", "btrim(\"Secret\") <> ''");
            AddRule(migrationBuilder, "WebhookSubscriptions", "CK_WebhookSubscriptions_Url", "\"Url\" ILIKE 'https://%'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EndedSessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WebhookSubscriptions_Events",
                table: "WebhookSubscriptions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WebhookSubscriptions_Secret",
                table: "WebhookSubscriptions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WebhookSubscriptions_Url",
                table: "WebhookSubscriptions");

            migrationBuilder.DropIndex(
                name: "IX_UserSessions_FamilyHash",
                table: "UserSessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_UserSessions_ExpiresAt",
                table: "UserSessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_UserSessions_TokenHash",
                table: "UserSessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ApiKeys_KeyHash",
                table: "ApiKeys");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ApiKeys_RateLimitTps",
                table: "ApiKeys");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountErasures_FollowUpSentAt",
                table: "AccountErasures");

            migrationBuilder.DropColumn(
                name: "FamilyHash",
                table: "UserSessions");
        }

        private static void AddRule(MigrationBuilder migrationBuilder, string table, string name, string condition) =>
            migrationBuilder.Sql($"ALTER TABLE \"{table}\" ADD CONSTRAINT \"{name}\" CHECK ({condition}) NOT VALID;");
    }
}
