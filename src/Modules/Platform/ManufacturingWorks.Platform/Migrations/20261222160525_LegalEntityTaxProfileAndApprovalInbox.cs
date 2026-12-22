using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class LegalEntityTaxProfileAndApprovalInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_vat_registered",
                schema: "platform",
                table: "legal_entities",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "registered_address",
                schema: "platform",
                table: "legal_entities",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_office_code",
                schema: "platform",
                table: "legal_entities",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_registration_number",
                schema: "platform",
                table: "legal_entities",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_approval_instances_inbox",
                schema: "platform",
                table: "approval_instances",
                columns: new[] { "tenant_id", "status", "created_at" });

            migrationBuilder.Sql(
                """
                INSERT INTO platform.document_series
                    (id, tenant_id, legal_entity_id, version, module, document_type, prefix, year, next_number, financial)
                SELECT gen_random_uuid(), l.tenant_id, l.id, 1, 'Accounting', 'tax_invoice', 'FKT',
                       EXTRACT(YEAR FROM (now() AT TIME ZONE l.time_zone))::int, 1, true
                FROM platform.legal_entities l
                WHERE NOT EXISTS (
                    SELECT 1
                    FROM platform.document_series s
                    WHERE s.tenant_id = l.tenant_id
                      AND s.legal_entity_id = l.id
                      AND s.module = 'Accounting'
                      AND s.document_type = 'tax_invoice'
                      AND s.year = EXTRACT(YEAR FROM (now() AT TIME ZONE l.time_zone))::int);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_approval_instances_inbox",
                schema: "platform",
                table: "approval_instances");

            migrationBuilder.DropColumn(
                name: "is_vat_registered",
                schema: "platform",
                table: "legal_entities");

            migrationBuilder.DropColumn(
                name: "registered_address",
                schema: "platform",
                table: "legal_entities");

            migrationBuilder.DropColumn(
                name: "tax_office_code",
                schema: "platform",
                table: "legal_entities");

            migrationBuilder.DropColumn(
                name: "tax_registration_number",
                schema: "platform",
                table: "legal_entities");
        }
    }
}
