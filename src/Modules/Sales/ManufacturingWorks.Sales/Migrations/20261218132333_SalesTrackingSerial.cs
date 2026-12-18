using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class SalesTrackingSerial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "serial_id",
                schema: "sales",
                table: "sales_return_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "serial_id",
                schema: "sales",
                table: "sales_order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "lot_id",
                schema: "sales",
                table: "sales_order_line_reservations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "serial_id",
                schema: "sales",
                table: "sales_order_line_reservations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "serial_id",
                schema: "sales",
                table: "delivery_request_lines",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "serial_id",
                schema: "sales",
                table: "sales_return_lines");

            migrationBuilder.DropColumn(
                name: "serial_id",
                schema: "sales",
                table: "sales_order_lines");

            migrationBuilder.DropColumn(
                name: "lot_id",
                schema: "sales",
                table: "sales_order_line_reservations");

            migrationBuilder.DropColumn(
                name: "serial_id",
                schema: "sales",
                table: "sales_order_line_reservations");

            migrationBuilder.DropColumn(
                name: "serial_id",
                schema: "sales",
                table: "delivery_request_lines");
        }
    }
}
