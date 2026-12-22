using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class ProductionOperationProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "completed_at",
                schema: "manufacturing",
                table: "production_order_operations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "operator_user_id",
                schema: "manufacturing",
                table: "production_order_operations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "started_at",
                schema: "manufacturing",
                table: "production_order_operations",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "completed_at",
                schema: "manufacturing",
                table: "production_order_operations");

            migrationBuilder.DropColumn(
                name: "operator_user_id",
                schema: "manufacturing",
                table: "production_order_operations");

            migrationBuilder.DropColumn(
                name: "started_at",
                schema: "manufacturing",
                table: "production_order_operations");
        }
    }
}
