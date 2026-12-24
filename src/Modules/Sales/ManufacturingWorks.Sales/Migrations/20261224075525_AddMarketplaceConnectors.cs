using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketplaceConnectors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "marketplace_connectors",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_shop_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    default_customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    default_warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    default_storage_location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    default_requested_delivery_days = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_connectors", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_connectors_tenant_id_legal_entity_id_active",
                schema: "sales",
                table: "marketplace_connectors",
                columns: new[] { "tenant_id", "legal_entity_id", "active" });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_connectors_tenant_id_provider_external_shop_id",
                schema: "sales",
                table: "marketplace_connectors",
                columns: new[] { "tenant_id", "provider", "external_shop_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "marketplace_connectors",
                schema: "sales");
        }
    }
}
