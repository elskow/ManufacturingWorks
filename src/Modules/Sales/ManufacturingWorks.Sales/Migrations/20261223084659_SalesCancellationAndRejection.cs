using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class SalesCancellationAndRejection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cancellation_reason",
                schema: "sales",
                table: "sales_returns",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                schema: "sales",
                table: "sales_returns",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "rejected_at",
                schema: "sales",
                table: "quotations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rejection_reason",
                schema: "sales",
                table: "quotations",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cancellation_reason",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                schema: "sales",
                table: "delivery_requests",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "cancellation_reason",
                schema: "sales",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                schema: "sales",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "rejected_at",
                schema: "sales",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "rejection_reason",
                schema: "sales",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "cancellation_reason",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                schema: "sales",
                table: "delivery_requests");
        }
    }
}
