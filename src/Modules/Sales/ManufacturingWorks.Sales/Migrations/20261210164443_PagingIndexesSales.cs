using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesSales : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_sales_returns_tenant_id_id",
                schema: "sales",
                table: "sales_returns",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_orders_tenant_id_id",
                schema: "sales",
                table: "sales_orders",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_quotations_tenant_id_id",
                schema: "sales",
                table: "quotations",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_delivery_requests_tenant_id_id",
                schema: "sales",
                table: "delivery_requests",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoice_requests_tenant_id_id",
                schema: "sales",
                table: "customer_invoice_requests",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sales_returns_tenant_id_id",
                schema: "sales",
                table: "sales_returns");

            migrationBuilder.DropIndex(
                name: "ix_sales_orders_tenant_id_id",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropIndex(
                name: "ix_quotations_tenant_id_id",
                schema: "sales",
                table: "quotations");

            migrationBuilder.DropIndex(
                name: "ix_delivery_requests_tenant_id_id",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropIndex(
                name: "ix_customer_invoice_requests_tenant_id_id",
                schema: "sales",
                table: "customer_invoice_requests");
        }
    }
}
