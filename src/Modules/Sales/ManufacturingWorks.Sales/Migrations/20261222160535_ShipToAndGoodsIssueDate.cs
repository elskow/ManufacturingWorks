using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class ShipToAndGoodsIssueDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sales_orders_tenant_id_source_quotation_id",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.AddColumn<DateOnly>(
                name: "customer_purchase_order_date",
                schema: "sales",
                table: "sales_orders",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "customer_purchase_order_number",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_city",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_contact_email",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_contact_name",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_contact_phone",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_country_code",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_line1",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_line2",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_name",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_postal_code",
                schema: "sales",
                table: "sales_orders",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_quotation_line_id",
                schema: "sales",
                table: "sales_order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "goods_issue_at",
                schema: "sales",
                table: "delivery_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "goods_issue_date",
                schema: "sales",
                table: "delivery_requests",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "invoice_date",
                schema: "sales",
                table: "delivery_requests",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_city",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_contact_email",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_contact_name",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_contact_phone",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_country_code",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_line1",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_line2",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_name",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ship_to_postal_code",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "invoice_date",
                schema: "sales",
                table: "customer_invoice_requests",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.Sql(
                """
                UPDATE sales.customer_invoice_requests AS request
                SET invoice_date = delivery.ship_date
                FROM sales.delivery_requests AS delivery
                WHERE delivery.id = request.delivery_request_id
                  AND delivery.tenant_id = request.tenant_id;
                """);

            migrationBuilder.CreateIndex(
                name: "ux_sales_orders_source_quotation",
                schema: "sales",
                table: "sales_orders",
                columns: new[] { "tenant_id", "source_quotation_id" },
                unique: true,
                filter: "source_quotation_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_lines_tenant_id_source_quotation_line_id",
                schema: "sales",
                table: "sales_order_lines",
                columns: new[] { "tenant_id", "source_quotation_line_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_sales_orders_source_quotation",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropIndex(
                name: "ix_sales_order_lines_tenant_id_source_quotation_line_id",
                schema: "sales",
                table: "sales_order_lines");

            migrationBuilder.DropColumn(
                name: "customer_purchase_order_date",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "customer_purchase_order_number",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_city",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_contact_email",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_contact_name",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_contact_phone",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_country_code",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_line1",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_line2",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_name",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "ship_to_postal_code",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "source_quotation_line_id",
                schema: "sales",
                table: "sales_order_lines");

            migrationBuilder.DropColumn(
                name: "goods_issue_at",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "goods_issue_date",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "invoice_date",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_city",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_contact_email",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_contact_name",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_contact_phone",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_country_code",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_line1",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_line2",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_name",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "ship_to_postal_code",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "invoice_date",
                schema: "sales",
                table: "customer_invoice_requests");

            migrationBuilder.CreateIndex(
                name: "ix_sales_orders_tenant_id_source_quotation_id",
                schema: "sales",
                table: "sales_orders",
                columns: new[] { "tenant_id", "source_quotation_id" });
        }
    }
}
