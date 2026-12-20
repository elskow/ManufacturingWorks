using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class TaxJurisdictionMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "jurisdiction",
                schema: "accounting",
                table: "tax_transactions",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "report_code",
                schema: "accounting",
                table: "tax_transactions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "jurisdiction",
                schema: "accounting",
                table: "tax_codes",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "report_code",
                schema: "accounting",
                table: "tax_codes",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "jurisdiction",
                schema: "accounting",
                table: "tax_transactions");

            migrationBuilder.DropColumn(
                name: "report_code",
                schema: "accounting",
                table: "tax_transactions");

            migrationBuilder.DropColumn(
                name: "jurisdiction",
                schema: "accounting",
                table: "tax_codes");

            migrationBuilder.DropColumn(
                name: "report_code",
                schema: "accounting",
                table: "tax_codes");
        }
    }
}
