using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class AddCoretaxSubmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tax_invoice_coretax_submissions",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    payload_schema = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload_json = table.Column<string>(type: "jsonb", nullable: false),
                    external_submission_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    requested_by_actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    claimed_by_actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_invoice_coretax_submissions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoice_coretax_submissions_tenant_id_legal_entity_id_s~",
                schema: "accounting",
                table: "tax_invoice_coretax_submissions",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoice_coretax_submissions_tenant_id_tax_invoice_id_pr~",
                schema: "accounting",
                table: "tax_invoice_coretax_submissions",
                columns: new[] { "tenant_id", "tax_invoice_id", "provider" },
                unique: true,
                filter: "status IN ('pending', 'submitted', 'accepted')");

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoice_coretax_submissions_tenant_id_tax_invoice_id_re~",
                schema: "accounting",
                table: "tax_invoice_coretax_submissions",
                columns: new[] { "tenant_id", "tax_invoice_id", "requested_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tax_invoice_coretax_submissions",
                schema: "accounting");
        }
    }
}
