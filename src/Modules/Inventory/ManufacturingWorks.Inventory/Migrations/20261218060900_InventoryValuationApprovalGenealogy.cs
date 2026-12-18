using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class InventoryValuationApprovalGenealogy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "release_reason",
                schema: "inventory",
                table: "reservations",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "released_by",
                schema: "inventory",
                table: "reservations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "approval_instance_id",
                schema: "inventory",
                table: "cycle_counts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "stock_valuations",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    average_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_valuations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_valuations_tenant_id_legal_entity_id_item_id",
                schema: "inventory",
                table: "stock_valuations",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id" },
                unique: true);

            migrationBuilder.Sql(
                """
                INSERT INTO inventory.stock_valuations
                    (id, tenant_id, legal_entity_id, item_id, quantity, value, average_cost, version, updated_at)
                SELECT
                    gen_random_uuid(),
                    b.tenant_id,
                    b.legal_entity_id,
                    b.item_id,
                    ROUND(SUM(b.quantity), 6),
                    ROUND(SUM(b.value), 4),
                    CASE
                        WHEN SUM(b.quantity) = 0 THEN 0
                        ELSE ROUND(ROUND(SUM(b.value), 4) / SUM(b.quantity), 4)
                    END,
                    1,
                    NOW()
                FROM inventory.stock_balances b
                WHERE b.stock_status NOT IN ('in_transit', 'scrap')
                GROUP BY b.tenant_id, b.legal_entity_id, b.item_id
                ON CONFLICT (tenant_id, legal_entity_id, item_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_valuations",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "release_reason",
                schema: "inventory",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "released_by",
                schema: "inventory",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "approval_instance_id",
                schema: "inventory",
                table: "cycle_counts");
        }
    }
}
