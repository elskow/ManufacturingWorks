using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class AddPickPackDeliveryInstructions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "carrier",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "shipping_instructions",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "special_handling",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tracking_number",
                schema: "sales",
                table: "delivery_requests",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pack_records",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    package_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    gross_weight = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    dimensions = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    packed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    packed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pack_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_pack_records_delivery_requests_delivery_request_id",
                        column: x => x.delivery_request_id,
                        principalSchema: "sales",
                        principalTable: "delivery_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pick_tasks",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pick_tasks", x => x.id);
                    table.ForeignKey(
                        name: "fk_pick_tasks_delivery_requests_delivery_request_id",
                        column: x => x.delivery_request_id,
                        principalSchema: "sales",
                        principalTable: "delivery_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pack_record_lines",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pack_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_request_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    serial_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pack_record_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_pack_record_lines_delivery_request_lines_delivery_request_l~",
                        column: x => x.delivery_request_line_id,
                        principalSchema: "sales",
                        principalTable: "delivery_request_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_pack_record_lines_pack_records_pack_record_id",
                        column: x => x.pack_record_id,
                        principalSchema: "sales",
                        principalTable: "pack_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pick_task_lines",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pick_task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    delivery_request_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    serial_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    picked_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    storage_location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pick_task_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_pick_task_lines_delivery_request_lines_delivery_request_lin~",
                        column: x => x.delivery_request_line_id,
                        principalSchema: "sales",
                        principalTable: "delivery_request_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_pick_task_lines_pick_tasks_pick_task_id",
                        column: x => x.pick_task_id,
                        principalSchema: "sales",
                        principalTable: "pick_tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pack_record_lines_delivery_request_line_id",
                schema: "sales",
                table: "pack_record_lines",
                column: "delivery_request_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_pack_record_lines_pack_record_id",
                schema: "sales",
                table: "pack_record_lines",
                column: "pack_record_id");

            migrationBuilder.CreateIndex(
                name: "ix_pack_record_lines_tenant_id_delivery_request_line_id",
                schema: "sales",
                table: "pack_record_lines",
                columns: new[] { "tenant_id", "delivery_request_line_id" });

            migrationBuilder.CreateIndex(
                name: "ix_pack_record_lines_tenant_id_pack_record_id",
                schema: "sales",
                table: "pack_record_lines",
                columns: new[] { "tenant_id", "pack_record_id" });

            migrationBuilder.CreateIndex(
                name: "ix_pack_records_delivery_request_id",
                schema: "sales",
                table: "pack_records",
                column: "delivery_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_pack_records_tenant_id_delivery_request_id_packed_at",
                schema: "sales",
                table: "pack_records",
                columns: new[] { "tenant_id", "delivery_request_id", "packed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_pack_records_tenant_id_id",
                schema: "sales",
                table: "pack_records",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_pack_records_tenant_id_legal_entity_id_package_number",
                schema: "sales",
                table: "pack_records",
                columns: new[] { "tenant_id", "legal_entity_id", "package_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pick_task_lines_delivery_request_line_id",
                schema: "sales",
                table: "pick_task_lines",
                column: "delivery_request_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_pick_task_lines_pick_task_id",
                schema: "sales",
                table: "pick_task_lines",
                column: "pick_task_id");

            migrationBuilder.CreateIndex(
                name: "ix_pick_task_lines_tenant_id_delivery_request_line_id",
                schema: "sales",
                table: "pick_task_lines",
                columns: new[] { "tenant_id", "delivery_request_line_id" });

            migrationBuilder.CreateIndex(
                name: "ix_pick_task_lines_tenant_id_pick_task_id_line_number",
                schema: "sales",
                table: "pick_task_lines",
                columns: new[] { "tenant_id", "pick_task_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pick_tasks_delivery_request_id",
                schema: "sales",
                table: "pick_tasks",
                column: "delivery_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_pick_tasks_tenant_id_delivery_request_id_status",
                schema: "sales",
                table: "pick_tasks",
                columns: new[] { "tenant_id", "delivery_request_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_pick_tasks_tenant_id_id",
                schema: "sales",
                table: "pick_tasks",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_pick_tasks_tenant_id_legal_entity_id_number",
                schema: "sales",
                table: "pick_tasks",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pick_tasks_tenant_id_legal_entity_id_status",
                schema: "sales",
                table: "pick_tasks",
                columns: new[] { "tenant_id", "legal_entity_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_pick_tasks_active_delivery",
                schema: "sales",
                table: "pick_tasks",
                columns: new[] { "tenant_id", "delivery_request_id" },
                unique: true,
                filter: "status IN ('open', 'in_progress')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pack_record_lines",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "pick_task_lines",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "pack_records",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "pick_tasks",
                schema: "sales");

            migrationBuilder.DropColumn(
                name: "carrier",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "shipping_instructions",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "special_handling",
                schema: "sales",
                table: "delivery_requests");

            migrationBuilder.DropColumn(
                name: "tracking_number",
                schema: "sales",
                table: "delivery_requests");
        }
    }
}
