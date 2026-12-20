using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Procurement.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseReturnDraftColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "lot_id",
                schema: "procurement",
                table: "purchase_return_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid[]>(
                name: "serial_ids",
                schema: "procurement",
                table: "purchase_return_lines",
                type: "uuid[]",
                nullable: false,
                defaultValue: new Guid[0]);

            migrationBuilder.AddColumn<Guid>(
                name: "warehouse_id",
                schema: "procurement",
                table: "purchase_return_lines",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "lot_id",
                schema: "procurement",
                table: "purchase_return_lines");

            migrationBuilder.DropColumn(
                name: "serial_ids",
                schema: "procurement",
                table: "purchase_return_lines");

            migrationBuilder.DropColumn(
                name: "warehouse_id",
                schema: "procurement",
                table: "purchase_return_lines");
        }
    }
}
