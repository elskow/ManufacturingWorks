using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class BackfillCycleCountSeries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                INSERT INTO platform.document_series (id, tenant_id, legal_entity_id, version, module, document_type, prefix, year, next_number, financial)
                SELECT gen_random_uuid(), le.tenant_id, le.id, 1, 'Inventory', 'cycle_count', 'CC',
                       EXTRACT(YEAR FROM CURRENT_TIMESTAMP AT TIME ZONE le.time_zone)::integer, 1, false
                FROM platform.legal_entities AS le
                ON CONFLICT (tenant_id, module, document_type, legal_entity_id, year) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DELETE FROM platform.document_series
                WHERE module = 'Inventory' AND document_type = 'cycle_count';
                """);
        }
    }
}
