using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenSW.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class AccountEnrollment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CatalogEnrollments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: true),
                    CodeDigest = table.Column<byte[]>(type: "bytea", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CodeIssuedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CodeExpiresAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CodeConsumedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailedAttempts = table.Column<int>(type: "integer", nullable: false),
                    Resends = table.Column<int>(type: "integer", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProvisioningStage = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ProvisioningAttempts = table.Column<int>(type: "integer", nullable: false),
                    RetryAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogEnrollments", x => x.Id);
                    table.CheckConstraint("CK_CatalogEnrollments_Digest", "length(\"CodeDigest\") = 32");
                    table.CheckConstraint("CK_CatalogEnrollments_Reservation", "(\"AccountId\" IS NULL AND \"BindingId\" IS NULL)\nOR (\"AccountId\" IS NOT NULL AND \"BindingId\" IS NOT NULL\n    AND \"CodeConsumedAtUtc\" IS NOT NULL AND \"CodeDigest\" IS NULL AND \"PasswordHash\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_CatalogEnrollments_CatalogAccounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "CatalogAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CatalogEnrollments_CatalogBindings_BindingId",
                        column: x => x.BindingId,
                        principalTable: "CatalogBindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CatalogPasswordResetGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedBySubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    IssuedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReplacedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConsumedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConsumedBySubjectId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogPasswordResetGrants", x => x.Id);
                    table.CheckConstraint("CK_CatalogPasswordResetGrants_Digest", "length(\"Digest\") = 32");
                    table.CheckConstraint("CK_CatalogPasswordResetGrants_Expiry", "\"ExpiresAtUtc\" > \"IssuedAtUtc\"");
                    table.ForeignKey(
                        name: "FK_CatalogPasswordResetGrants_CatalogAccounts_AccountId_Subjec~",
                        columns: x => new { x.AccountId, x.SubjectId },
                        principalTable: "CatalogAccounts",
                        principalColumns: new[] { "Id", "SubjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CatalogPasswordResetGrants_CatalogUsers_ConsumedBySubjectId",
                        column: x => x.ConsumedBySubjectId,
                        principalTable: "CatalogUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CatalogPasswordResetGrants_CatalogUsers_IssuedBySubjectId",
                        column: x => x.IssuedBySubjectId,
                        principalTable: "CatalogUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEnrollments_AccountId",
                table: "CatalogEnrollments",
                column: "AccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEnrollments_BindingId",
                table: "CatalogEnrollments",
                column: "BindingId");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEnrollments_NormalizedEmail_CreatedAtUtc",
                table: "CatalogEnrollments",
                columns: new[] { "NormalizedEmail", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEnrollments_NormalizedEmail_RequestId",
                table: "CatalogEnrollments",
                columns: new[] { "NormalizedEmail", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEnrollments_RetryAtUtc",
                table: "CatalogEnrollments",
                column: "RetryAtUtc",
                filter: "\"RetryAtUtc\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogPasswordResetGrants_AccountId_SubjectId",
                table: "CatalogPasswordResetGrants",
                columns: new[] { "AccountId", "SubjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogPasswordResetGrants_ConsumedBySubjectId",
                table: "CatalogPasswordResetGrants",
                column: "ConsumedBySubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogPasswordResetGrants_IssuedBySubjectId",
                table: "CatalogPasswordResetGrants",
                column: "IssuedBySubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogPasswordResetGrants_SubjectId",
                table: "CatalogPasswordResetGrants",
                column: "SubjectId",
                unique: true,
                filter: "\"ReplacedAtUtc\" IS NULL AND \"ConsumedAtUtc\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CatalogEnrollments");

            migrationBuilder.DropTable(
                name: "CatalogPasswordResetGrants");

        }
    }
}
