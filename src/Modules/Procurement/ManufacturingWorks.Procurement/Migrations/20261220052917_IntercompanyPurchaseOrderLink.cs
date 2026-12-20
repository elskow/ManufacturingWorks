using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Procurement.Migrations
{
    /// <inheritdoc />
    public partial class IntercompanyPurchaseOrderLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "counterpart_legal_entity_id",
                schema: "procurement",
                table: "purchase_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "intercompany_sales_order_id",
                schema: "procurement",
                table: "purchase_orders",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "counterpart_legal_entity_id",
                schema: "procurement",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "intercompany_sales_order_id",
                schema: "procurement",
                table: "purchase_orders");
        }
    }
}
