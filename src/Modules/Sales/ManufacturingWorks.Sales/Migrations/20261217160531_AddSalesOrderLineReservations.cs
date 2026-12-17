using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesOrderLineReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sales_order_line_reservations",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_order_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_order_line_reservations", x => x.id);
                    table.ForeignKey(
                        name: "fk_sales_order_line_reservations_sales_order_lines_sales_order~",
                        column: x => x.sales_order_line_id,
                        principalSchema: "sales",
                        principalTable: "sales_order_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_line_reservations_sales_order_line_id",
                schema: "sales",
                table: "sales_order_line_reservations",
                column: "sales_order_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_line_reservations_tenant_id_reservation_id",
                schema: "sales",
                table: "sales_order_line_reservations",
                columns: new[] { "tenant_id", "reservation_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_line_reservations_tenant_id_sales_order_line_id",
                schema: "sales",
                table: "sales_order_line_reservations",
                columns: new[] { "tenant_id", "sales_order_line_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sales_order_line_reservations",
                schema: "sales");
        }
    }
}
