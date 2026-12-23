using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class AddTaxInvoiceIdentityTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "buyer_tax_registration_type",
                schema: "accounting",
                table: "tax_invoices",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_tax_registration_type",
                schema: "accounting",
                table: "tax_invoices",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "buyer_tax_registration_type",
                schema: "accounting",
                table: "tax_invoices");

            migrationBuilder.DropColumn(
                name: "seller_tax_registration_type",
                schema: "accounting",
                table: "tax_invoices");
        }
    }
}
