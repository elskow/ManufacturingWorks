using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class AddSupplierPaymentWithholding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "withholding_account_id",
                schema: "accounting",
                table: "supplier_payments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "withholding_tax_amount",
                schema: "accounting",
                table: "supplier_payments",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "withholding_tax_base",
                schema: "accounting",
                table: "supplier_payments",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "withholding_tax_code",
                schema: "accounting",
                table: "supplier_payments",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "withholding_account_id",
                schema: "accounting",
                table: "supplier_payments");

            migrationBuilder.DropColumn(
                name: "withholding_tax_amount",
                schema: "accounting",
                table: "supplier_payments");

            migrationBuilder.DropColumn(
                name: "withholding_tax_base",
                schema: "accounting",
                table: "supplier_payments");

            migrationBuilder.DropColumn(
                name: "withholding_tax_code",
                schema: "accounting",
                table: "supplier_payments");
        }
    }
}
