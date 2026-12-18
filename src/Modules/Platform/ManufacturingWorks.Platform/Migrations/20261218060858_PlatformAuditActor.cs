using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAuditActor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "actor",
                schema: "platform",
                table: "audit_records",
                type: "character varying(96)",
                maxLength: 96,
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE platform.document_series AS ds
                SET prefix = v.new_prefix
                FROM (VALUES
                    ('Accounting', 'journal_entry', 'JE', 'MJ'),
                    ('Accounting', 'supplier_invoice', 'SI', 'PI'),
                    ('Accounting', 'customer_invoice', 'CI', 'SI')
                ) AS v(module, document_type, old_prefix, new_prefix)
                WHERE ds.module = v.module
                  AND ds.document_type = v.document_type
                  AND ds.prefix = v.old_prefix
                  AND ds.next_number = 1;

                INSERT INTO platform.document_series
                    (id, tenant_id, legal_entity_id, version, module, document_type, prefix, year, next_number, financial)
                SELECT
                    gen_random_uuid(),
                    le.tenant_id,
                    le.id,
                    1,
                    'Accounting',
                    v.document_type,
                    v.prefix,
                    EXTRACT(YEAR FROM timezone(le.time_zone, NOW()))::int,
                    1,
                    true
                FROM platform.legal_entities AS le
                CROSS JOIN (VALUES
                    ('supplier_credit_note', 'SCN'),
                    ('supplier_debit_note', 'SDN')
                ) AS v(document_type, prefix)
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "actor",
                schema: "platform",
                table: "audit_records");

            migrationBuilder.Sql(
                """
                UPDATE platform.document_series AS ds
                SET prefix = v.old_prefix
                FROM (VALUES
                    ('Accounting', 'journal_entry', 'JE', 'MJ'),
                    ('Accounting', 'supplier_invoice', 'SI', 'PI'),
                    ('Accounting', 'customer_invoice', 'CI', 'SI')
                ) AS v(module, document_type, old_prefix, new_prefix)
                WHERE ds.module = v.module
                  AND ds.document_type = v.document_type
                  AND ds.prefix = v.new_prefix
                  AND ds.next_number = 1;
                """);
        }
    }
}
