using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PlatformIntegrationReferencesInboxReplay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_webhook_deliveries_subscription_id_module_event_id",
                schema: "platform",
                table: "webhook_deliveries");

            migrationBuilder.AddColumn<Guid>(
                name: "replay_of_delivery_id",
                schema: "platform",
                table: "webhook_deliveries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "sandbox",
                schema: "platform",
                table: "webhook_deliveries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "integration_external_references",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_system = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    external_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_external_references", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_external_references_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "platform",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_inbox_messages",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    external_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    response_json = table.Column<string>(type: "text", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_inbox_messages", x => x.id);
                    table.CheckConstraint("integration_inbox_messages_key_required", "idempotency_key IS NOT NULL OR external_id IS NOT NULL");
                    table.ForeignKey(
                        name: "fk_integration_inbox_messages_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "platform",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_webhook_deliveries_subscription_id_module_event_id",
                schema: "platform",
                table: "webhook_deliveries",
                columns: new[] { "subscription_id", "module", "event_id" },
                unique: true,
                filter: "replay_of_delivery_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_integration_external_references_entity",
                schema: "platform",
                table: "integration_external_references",
                columns: new[] { "tenant_id", "entity_type", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_external_references_mapping",
                schema: "platform",
                table: "integration_external_references",
                columns: new[] { "tenant_id", "module", "entity_type", "external_system", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_integration_external_references_resolve",
                schema: "platform",
                table: "integration_external_references",
                columns: new[] { "tenant_id", "external_system", "entity_type", "external_id" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_inbox_messages_external_id",
                schema: "platform",
                table: "integration_inbox_messages",
                columns: new[] { "tenant_id", "source", "external_id" },
                unique: true,
                filter: "external_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_integration_inbox_messages_idempotency_key",
                schema: "platform",
                table: "integration_inbox_messages",
                columns: new[] { "tenant_id", "source", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_integration_inbox_messages_received",
                schema: "platform",
                table: "integration_inbox_messages",
                columns: new[] { "tenant_id", "received_at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "integration_external_references",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "integration_inbox_messages",
                schema: "platform");

            migrationBuilder.DropIndex(
                name: "ix_webhook_deliveries_subscription_id_module_event_id",
                schema: "platform",
                table: "webhook_deliveries");

            migrationBuilder.DropColumn(
                name: "replay_of_delivery_id",
                schema: "platform",
                table: "webhook_deliveries");

            migrationBuilder.DropColumn(
                name: "sandbox",
                schema: "platform",
                table: "webhook_deliveries");

            migrationBuilder.CreateIndex(
                name: "ix_webhook_deliveries_subscription_id_module_event_id",
                schema: "platform",
                table: "webhook_deliveries",
                columns: new[] { "subscription_id", "module", "event_id" },
                unique: true);
        }
    }
}
