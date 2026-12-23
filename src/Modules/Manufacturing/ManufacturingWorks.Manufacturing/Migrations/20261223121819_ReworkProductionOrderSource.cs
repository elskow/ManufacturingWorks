using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class ReworkProductionOrderSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "source_nonconformance_id",
                schema: "manufacturing",
                table: "production_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_nonconformance_number",
                schema: "manufacturing",
                table: "production_orders",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_source_nonconformance_id",
                schema: "manufacturing",
                table: "production_orders",
                columns: new[] { "tenant_id", "source_nonconformance_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_production_orders_tenant_id_source_nonconformance_id",
                schema: "manufacturing",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "source_nonconformance_id",
                schema: "manufacturing",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "source_nonconformance_number",
                schema: "manufacturing",
                table: "production_orders");
        }
    }
}
