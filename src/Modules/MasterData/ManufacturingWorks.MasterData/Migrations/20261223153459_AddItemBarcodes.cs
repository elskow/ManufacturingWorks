using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class AddItemBarcodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "item_barcodes",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    value = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_item_barcodes", x => x.id);
                    table.CheckConstraint("item_barcodes_type_check", "type IN ('gtin-8', 'gtin-12', 'gtin-13', 'gtin-14', 'barcode')");
                    table.ForeignKey(
                        name: "fk_item_barcodes_items_item_id",
                        column: x => x.item_id,
                        principalSchema: "masterdata",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_item_id_is_primary",
                schema: "masterdata",
                table: "item_barcodes",
                columns: new[] { "item_id", "is_primary" },
                unique: true,
                filter: "is_primary");

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_tenant_id_id",
                schema: "masterdata",
                table: "item_barcodes",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_tenant_id_item_id",
                schema: "masterdata",
                table: "item_barcodes",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_tenant_id_value",
                schema: "masterdata",
                table: "item_barcodes",
                columns: new[] { "tenant_id", "value" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "item_barcodes",
                schema: "masterdata");
        }
    }
}
