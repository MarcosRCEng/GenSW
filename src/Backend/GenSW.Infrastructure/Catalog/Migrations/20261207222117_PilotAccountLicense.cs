using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenSW.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class PilotAccountLicense : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AnimalsGranted",
                table: "CatalogAccounts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LicenseCatalogRevision",
                table: "CatalogAccounts",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "LicenseCohort",
                table: "CatalogAccounts",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<long>(
                name: "LicenseRevision",
                table: "CatalogAccounts",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            // Accounts still being provisioned from enrollment enter the pilot.
            // Published accounts and reservations for legacy adoption keep their existing access.
            migrationBuilder.Sql("""
                UPDATE "CatalogAccounts" AS account
                SET "LicenseCohort" = 2
                WHERE account."State" = 1
                  AND EXISTS (
                    SELECT 1 FROM "CatalogEnrollments" AS enrollment
                    WHERE enrollment."AccountId" = account."Id"
                  );

                ALTER TABLE "CatalogAccounts"
                    ALTER COLUMN "AnimalsGranted" DROP DEFAULT,
                    ALTER COLUMN "LicenseCatalogRevision" DROP DEFAULT,
                    ALTER COLUMN "LicenseCohort" DROP DEFAULT,
                    ALTER COLUMN "LicenseRevision" DROP DEFAULT;
                """);

            migrationBuilder.CreateTable(
                name: "CatalogLicenseAudits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperatorId = table.Column<Guid>(type: "uuid", nullable: false),
                    CatalogRevision = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ExpectedRevision = table.Column<long>(type: "bigint", nullable: false),
                    AnimalsRequested = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Result = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogLicenseAudits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CatalogLicenseAudits_CatalogAccounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "CatalogAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CatalogLicenseAudits_CatalogUsers_OperatorId",
                        column: x => x.OperatorId,
                        principalTable: "CatalogUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_CatalogAccounts_License",
                table: "CatalogAccounts",
                sql: " \"LicenseCohort\" IN (1, 2) AND \"LicenseCatalogRevision\" > 0 AND \"LicenseRevision\" > 0 AND (\"LicenseCohort\" = 2 OR NOT \"AnimalsGranted\") ");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogLicenseAudits_AccountId_OccurredAtUtc",
                table: "CatalogLicenseAudits",
                columns: new[] { "AccountId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogLicenseAudits_OperatorId",
                table: "CatalogLicenseAudits",
                column: "OperatorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CatalogLicenseAudits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CatalogAccounts_License",
                table: "CatalogAccounts");

            migrationBuilder.DropColumn(
                name: "AnimalsGranted",
                table: "CatalogAccounts");

            migrationBuilder.DropColumn(
                name: "LicenseCatalogRevision",
                table: "CatalogAccounts");

            migrationBuilder.DropColumn(
                name: "LicenseCohort",
                table: "CatalogAccounts");

            migrationBuilder.DropColumn(
                name: "LicenseRevision",
                table: "CatalogAccounts");
        }
    }
}
