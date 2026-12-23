using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class AddPriceBreaks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "price_breaks",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_list_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    minimum_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_breaks", x => x.id);
                    table.CheckConstraint("price_breaks_minimum_quantity_check", "minimum_quantity > 0");
                    table.CheckConstraint("price_breaks_unit_price_check", "unit_price >= 0");
                    table.ForeignKey(
                        name: "fk_price_breaks_price_list_entries_price_list_entry_id",
                        column: x => x.price_list_entry_id,
                        principalSchema: "masterdata",
                        principalTable: "price_list_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_price_breaks_price_list_entry_id",
                schema: "masterdata",
                table: "price_breaks",
                column: "price_list_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_breaks_tenant_id_id",
                schema: "masterdata",
                table: "price_breaks",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_price_breaks_tenant_id_price_list_entry_id_minimum_quantity",
                schema: "masterdata",
                table: "price_breaks",
                columns: new[] { "tenant_id", "price_list_entry_id", "minimum_quantity" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_breaks",
                schema: "masterdata");
        }
    }
}
