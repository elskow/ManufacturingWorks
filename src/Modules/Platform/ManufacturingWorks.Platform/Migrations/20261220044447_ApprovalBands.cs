using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class ApprovalBands : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "current_step_order",
                schema: "platform",
                table: "approval_instances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "total_steps",
                schema: "platform",
                table: "approval_instances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "approval_band_steps",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    band_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step_order = table.Column<int>(type: "integer", nullable: false),
                    approver_role_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_band_steps", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "approval_bands",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    min_amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_bands", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "approval_steps",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step_order = table.Column<int>(type: "integer", nullable: false),
                    approver_role_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_steps", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_approval_band_steps_band_id_step_order",
                schema: "platform",
                table: "approval_band_steps",
                columns: new[] { "band_id", "step_order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_approval_bands_tenant_id_legal_entity_id_document_type_min_~",
                schema: "platform",
                table: "approval_bands",
                columns: new[] { "tenant_id", "legal_entity_id", "document_type", "min_amount", "effective_from" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_approval_steps_instance_id_step_order",
                schema: "platform",
                table: "approval_steps",
                columns: new[] { "instance_id", "step_order" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "approval_band_steps",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "approval_bands",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "approval_steps",
                schema: "platform");

            migrationBuilder.DropColumn(
                name: "current_step_order",
                schema: "platform",
                table: "approval_instances");

            migrationBuilder.DropColumn(
                name: "total_steps",
                schema: "platform",
                table: "approval_instances");
        }
    }
}
