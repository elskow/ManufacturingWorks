using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class PriceRangeExclusionConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist");
            migrationBuilder.Sql("""
                ALTER TABLE masterdata.price_list_entries
                ADD CONSTRAINT price_list_entries_active_range_excl
                EXCLUDE USING gist (
                    price_list_id WITH =,
                    item_id WITH =,
                    daterange(effective_from, COALESCE(effective_to, DATE '9999-12-31'), '[]') WITH &&
                ) WHERE (is_active)
                """);
            migrationBuilder.Sql("""
                ALTER TABLE masterdata.supplier_item_prices
                ADD CONSTRAINT supplier_item_prices_active_range_excl
                EXCLUDE USING gist (
                    tenant_id WITH =,
                    legal_entity_id WITH =,
                    supplier_id WITH =,
                    item_id WITH =,
                    daterange(effective_from, COALESCE(effective_to, DATE '9999-12-31'), '[]') WITH &&
                ) WHERE (is_active)
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE masterdata.supplier_item_prices DROP CONSTRAINT supplier_item_prices_active_range_excl");
            migrationBuilder.Sql("ALTER TABLE masterdata.price_list_entries DROP CONSTRAINT price_list_entries_active_range_excl");
        }
    }
}
