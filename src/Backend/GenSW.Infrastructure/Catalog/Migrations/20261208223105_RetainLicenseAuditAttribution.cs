using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenSW.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class RetainLicenseAuditAttribution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CatalogLicenseAudits_CatalogUsers_OperatorId",
                table: "CatalogLicenseAudits");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddForeignKey(
                name: "FK_CatalogLicenseAudits_CatalogUsers_OperatorId",
                table: "CatalogLicenseAudits",
                column: "OperatorId",
                principalTable: "CatalogUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
