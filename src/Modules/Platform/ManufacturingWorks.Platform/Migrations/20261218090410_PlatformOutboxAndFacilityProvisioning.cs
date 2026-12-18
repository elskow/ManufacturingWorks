using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PlatformOutboxAndFacilityProvisioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "outbox_messages",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_messages", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_dispatched_at_occurred_at",
                schema: "platform",
                table: "outbox_messages",
                columns: new[] { "dispatched_at", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_tenant_id_dispatched_at_occurred_at",
                schema: "platform",
                table: "outbox_messages",
                columns: new[] { "tenant_id", "dispatched_at", "occurred_at" });

            migrationBuilder.Sql(
                """
                INSERT INTO platform.facilities
                    (id, tenant_id, legal_entity_id, version, code, name, address_line1, address_line2, city, postal_code, country_code, status, created_at, deactivated_at)
                SELECT
                    gen_random_uuid(),
                    le.tenant_id,
                    le.id,
                    1,
                    'MAIN',
                    'Main Facility',
                    le.name,
                    NULL,
                    'Headquarters',
                    NULL,
                    le.country_code,
                    'active',
                    NOW(),
                    NULL
                FROM platform.legal_entities AS le
                WHERE EXISTS (
                    SELECT 1
                    FROM platform.warehouses AS w
                    WHERE w.tenant_id = le.tenant_id
                      AND w.legal_entity_id = le.id
                      AND w.facility_id IS NULL)
                  AND NOT EXISTS (
                    SELECT 1
                    FROM platform.facilities AS f
                    WHERE f.tenant_id = le.tenant_id
                      AND f.legal_entity_id = le.id);

                UPDATE platform.warehouses AS w
                SET facility_id = COALESCE(
                    (SELECT f.id
                     FROM platform.facilities AS f
                     WHERE f.tenant_id = w.tenant_id
                       AND f.legal_entity_id = w.legal_entity_id
                       AND f.code = 'MAIN'
                     ORDER BY f.created_at, f.id
                     LIMIT 1),
                    (SELECT f.id
                     FROM platform.facilities AS f
                     WHERE f.tenant_id = w.tenant_id
                       AND f.legal_entity_id = w.legal_entity_id
                     ORDER BY f.created_at, f.id
                     LIMIT 1))
                WHERE w.facility_id IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "platform");
        }
    }
}
