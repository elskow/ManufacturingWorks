using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class CertificateOfAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "certificates_of_analysis",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    inspection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    issued_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    void_reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    snapshot_json = table.Column<string>(type: "jsonb", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_certificates_of_analysis", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_certificates_of_analysis_active_scope",
                schema: "quality",
                table: "certificates_of_analysis",
                columns: new[] { "tenant_id", "inspection_id", "lot_id" },
                unique: true,
                filter: "status <> 'voided'");

            migrationBuilder.CreateIndex(
                name: "ix_certificates_of_analysis_identity",
                schema: "quality",
                table: "certificates_of_analysis",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_certificates_of_analysis_inspection",
                schema: "quality",
                table: "certificates_of_analysis",
                columns: new[] { "tenant_id", "inspection_id" });

            migrationBuilder.CreateIndex(
                name: "ix_certificates_of_analysis_legal_entity_number",
                schema: "quality",
                table: "certificates_of_analysis",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_certificates_of_analysis_lot",
                schema: "quality",
                table: "certificates_of_analysis",
                columns: new[] { "tenant_id", "lot_id" });

            migrationBuilder.CreateIndex(
                name: "ix_certificates_of_analysis_scope",
                schema: "quality",
                table: "certificates_of_analysis",
                columns: new[] { "tenant_id", "legal_entity_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "certificates_of_analysis",
                schema: "quality");
        }
    }
}
