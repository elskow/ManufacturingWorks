using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class ExpandTaxRegistrationTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "tax_registrations_tax_type_check",
                schema: "masterdata",
                table: "tax_registrations");

            migrationBuilder.AddCheckConstraint(
                name: "tax_registrations_tax_type_check",
                schema: "masterdata",
                table: "tax_registrations",
                sql: "tax_type IN ('VAT', 'EXCISE', 'OTHER', 'NPWP', 'NIK')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "tax_registrations_tax_type_check",
                schema: "masterdata",
                table: "tax_registrations");

            migrationBuilder.AddCheckConstraint(
                name: "tax_registrations_tax_type_check",
                schema: "masterdata",
                table: "tax_registrations",
                sql: "tax_type IN ('VAT', 'EXCISE', 'OTHER')");
        }
    }
}
