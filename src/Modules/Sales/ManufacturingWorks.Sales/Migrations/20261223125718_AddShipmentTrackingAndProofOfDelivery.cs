using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class AddShipmentTrackingAndProofOfDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "shipments",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    shipment_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    delivery_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    carrier = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    tracking_number = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    shipped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    estimated_delivery_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shipments", x => x.id);
                    table.ForeignKey(
                        name: "fk_shipments_delivery_requests_delivery_request_id",
                        column: x => x.delivery_request_id,
                        principalSchema: "sales",
                        principalTable: "delivery_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "proofs_of_delivery",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    shipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    signature_text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    photo_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    document_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_proofs_of_delivery", x => x.id);
                    table.ForeignKey(
                        name: "fk_proofs_of_delivery_shipments_shipment_id",
                        column: x => x.shipment_id,
                        principalSchema: "sales",
                        principalTable: "shipments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shipment_events",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    location = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    shipment_version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shipment_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_shipment_events_shipments_shipment_id",
                        column: x => x.shipment_id,
                        principalSchema: "sales",
                        principalTable: "shipments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shipment_packages",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pack_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    package_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    gross_weight = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    dimensions = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shipment_packages", x => x.id);
                    table.ForeignKey(
                        name: "fk_shipment_packages_pack_records_pack_record_id",
                        column: x => x.pack_record_id,
                        principalSchema: "sales",
                        principalTable: "pack_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_shipment_packages_shipments_shipment_id",
                        column: x => x.shipment_id,
                        principalSchema: "sales",
                        principalTable: "shipments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_proofs_of_delivery_shipment_id",
                schema: "sales",
                table: "proofs_of_delivery",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_proofs_of_delivery_tenant_id_id",
                schema: "sales",
                table: "proofs_of_delivery",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_proofs_of_delivery_shipment",
                schema: "sales",
                table: "proofs_of_delivery",
                columns: new[] { "tenant_id", "shipment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_shipment_events_shipment_id",
                schema: "sales",
                table: "shipment_events",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipment_events_tenant_id_shipment_id_occurred_at",
                schema: "sales",
                table: "shipment_events",
                columns: new[] { "tenant_id", "shipment_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_shipment_packages_pack_record_id",
                schema: "sales",
                table: "shipment_packages",
                column: "pack_record_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipment_packages_shipment_id",
                schema: "sales",
                table: "shipment_packages",
                column: "shipment_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipment_packages_tenant_id_shipment_id",
                schema: "sales",
                table: "shipment_packages",
                columns: new[] { "tenant_id", "shipment_id" });

            migrationBuilder.CreateIndex(
                name: "ix_shipment_packages_tenant_id_shipment_id_pack_record_id",
                schema: "sales",
                table: "shipment_packages",
                columns: new[] { "tenant_id", "shipment_id", "pack_record_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_shipments_delivery_request_id",
                schema: "sales",
                table: "shipments",
                column: "delivery_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipments_tenant_id_carrier",
                schema: "sales",
                table: "shipments",
                columns: new[] { "tenant_id", "carrier" });

            migrationBuilder.CreateIndex(
                name: "ix_shipments_tenant_id_id",
                schema: "sales",
                table: "shipments",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_shipments_tenant_id_legal_entity_id_status_created_at",
                schema: "sales",
                table: "shipments",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_shipments_active_delivery",
                schema: "sales",
                table: "shipments",
                columns: new[] { "tenant_id", "delivery_request_id" },
                unique: true,
                filter: "status <> 'cancelled'");

            migrationBuilder.CreateIndex(
                name: "ux_shipments_number",
                schema: "sales",
                table: "shipments",
                columns: new[] { "tenant_id", "legal_entity_id", "shipment_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_shipments_tracking",
                schema: "sales",
                table: "shipments",
                columns: new[] { "tenant_id", "carrier", "tracking_number" },
                unique: true,
                filter: "tracking_number IS NOT NULL AND tracking_number <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "proofs_of_delivery",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "shipment_events",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "shipment_packages",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "shipments",
                schema: "sales");
        }
    }
}
