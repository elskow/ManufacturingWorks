using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class InventoryReservationLifecycleHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "consumed_at",
                schema: "inventory",
                table: "reservations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "reservation_releases",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_releases", x => x.id);
                    table.ForeignKey(
                        name: "fk_reservation_releases_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalSchema: "inventory",
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_releases_reservation_id",
                schema: "inventory",
                table: "reservation_releases",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_releases_tenant_id_created_at",
                schema: "inventory",
                table: "reservation_releases",
                columns: new[] { "tenant_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_releases_tenant_id_reservation_id",
                schema: "inventory",
                table: "reservation_releases",
                columns: new[] { "tenant_id", "reservation_id" });

            migrationBuilder.Sql(
                """
                INSERT INTO inventory.reservation_releases (id, tenant_id, reservation_id, quantity, created_at)
                SELECT gen_random_uuid(), r.tenant_id, r.id, r.released_quantity, COALESCE(r.released_at, r.created_at)
                FROM inventory.reservations r
                WHERE r.released_quantity > 0
                  AND NOT EXISTS (
                      SELECT 1 FROM inventory.reservation_releases rr WHERE rr.reservation_id = r.id
                  );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reservation_releases",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "consumed_at",
                schema: "inventory",
                table: "reservations");
        }
    }
}
