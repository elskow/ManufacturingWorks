using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class SalesProjectionsReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "disposition_reference",
                schema: "sales",
                table: "sales_returns",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_status",
                schema: "sales",
                table: "sales_returns",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "disposition_reference",
                schema: "sales",
                table: "sales_return_lines",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_status",
                schema: "sales",
                table: "sales_return_lines",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "price_reference_id",
                schema: "sales",
                table: "sales_order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_reference_id",
                schema: "sales",
                table: "quotation_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                schema: "sales",
                table: "customer_invoice_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "payment_terms_code",
                schema: "sales",
                table: "customer_invoice_requests",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_registration",
                schema: "sales",
                table: "customer_invoice_requests",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "disposition_reference",
                schema: "sales",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "stock_status",
                schema: "sales",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "disposition_reference",
                schema: "sales",
                table: "sales_return_lines");

            migrationBuilder.DropColumn(
                name: "stock_status",
                schema: "sales",
                table: "sales_return_lines");

            migrationBuilder.DropColumn(
                name: "price_reference_id",
                schema: "sales",
                table: "sales_order_lines");

            migrationBuilder.DropColumn(
                name: "price_reference_id",
                schema: "sales",
                table: "quotation_lines");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                schema: "sales",
                table: "customer_invoice_requests");

            migrationBuilder.DropColumn(
                name: "payment_terms_code",
                schema: "sales",
                table: "customer_invoice_requests");

            migrationBuilder.DropColumn(
                name: "tax_registration",
                schema: "sales",
                table: "customer_invoice_requests");
        }
    }
}
