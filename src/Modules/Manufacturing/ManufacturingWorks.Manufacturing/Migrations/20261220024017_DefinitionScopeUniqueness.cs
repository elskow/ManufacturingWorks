using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class DefinitionScopeUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_production_definitions_tenant_id_item_id",
                schema: "manufacturing",
                table: "production_definitions");

            migrationBuilder.DropIndex(
                name: "ix_production_definitions_tenant_id_legal_entity_id_item_id",
                schema: "manufacturing",
                table: "production_definitions");

            migrationBuilder.Sql("CREATE UNIQUE INDEX ux_production_definitions_scope ON manufacturing.production_definitions (tenant_id, legal_entity_id, facility_id, production_model, item_id) NULLS NOT DISTINCT");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_production_definitions_scope",
                schema: "manufacturing",
                table: "production_definitions");

            migrationBuilder.CreateIndex(
                name: "ix_production_definitions_tenant_id_item_id",
                schema: "manufacturing",
                table: "production_definitions",
                columns: new[] { "tenant_id", "item_id" },
                unique: true,
                filter: "legal_entity_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_production_definitions_tenant_id_legal_entity_id_item_id",
                schema: "manufacturing",
                table: "production_definitions",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id" },
                unique: true,
                filter: "legal_entity_id IS NOT NULL");
        }
    }
}
