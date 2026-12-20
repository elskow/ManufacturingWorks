using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class IntercompanySalesOrderLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "counterpart_legal_entity_id",
                schema: "sales",
                table: "sales_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "intercompany_purchase_order_id",
                schema: "sales",
                table: "sales_orders",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "counterpart_legal_entity_id",
                schema: "sales",
                table: "sales_orders");

            migrationBuilder.DropColumn(
                name: "intercompany_purchase_order_id",
                schema: "sales",
                table: "sales_orders");
        }
    }
}
