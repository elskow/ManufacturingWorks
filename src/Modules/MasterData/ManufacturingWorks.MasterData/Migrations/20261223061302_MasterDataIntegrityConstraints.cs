using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class MasterDataIntegrityConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE masterdata.price_list_entries DROP CONSTRAINT price_list_entries_active_range_excl");
            migrationBuilder.Sql("ALTER TABLE masterdata.supplier_item_prices DROP CONSTRAINT supplier_item_prices_active_range_excl");
            migrationBuilder.Sql("""
                ALTER TABLE masterdata.price_list_entries
                ADD CONSTRAINT price_list_entries_active_range_excl
                EXCLUDE USING gist (
                    tenant_id WITH =,
                    price_list_id WITH =,
                    item_id WITH =,
                    uom_code WITH =,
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
                    uom_code WITH =,
                    currency_code WITH =,
                    daterange(effective_from, COALESCE(effective_to, DATE '9999-12-31'), '[]') WITH &&
                ) WHERE (is_active)
                """);

            migrationBuilder.DropCheckConstraint(
                name: "supplier_item_prices_unit_price_check",
                schema: "masterdata",
                table: "supplier_item_prices");

            migrationBuilder.DropCheckConstraint(
                name: "price_list_entries_unit_price_check",
                schema: "masterdata",
                table: "price_list_entries");

            migrationBuilder.DropCheckConstraint(
                name: "payment_terms_discount_check",
                schema: "masterdata",
                table: "payment_terms");

            migrationBuilder.DropCheckConstraint(
                name: "payment_terms_net_days_check",
                schema: "masterdata",
                table: "payment_terms");

            migrationBuilder.AddCheckConstraint(
                name: "supplier_item_prices_unit_price_check",
                schema: "masterdata",
                table: "supplier_item_prices",
                sql: "unit_price > 0");

            migrationBuilder.AddCheckConstraint(
                name: "price_list_entries_unit_price_check",
                schema: "masterdata",
                table: "price_list_entries",
                sql: "unit_price > 0");

            migrationBuilder.AddCheckConstraint(
                name: "payment_terms_discount_check",
                schema: "masterdata",
                table: "payment_terms",
                sql: "(discount_days IS NULL AND discount_percent IS NULL) OR (discount_days IS NOT NULL AND discount_percent IS NOT NULL AND discount_days >= 0 AND discount_days <= net_days AND discount_percent >= 0 AND discount_percent <= 100)");

            migrationBuilder.AddCheckConstraint(
                name: "payment_terms_net_days_check",
                schema: "masterdata",
                table: "payment_terms",
                sql: "net_days BETWEEN 0 AND 365");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE masterdata.price_list_entries DROP CONSTRAINT price_list_entries_active_range_excl");
            migrationBuilder.Sql("ALTER TABLE masterdata.supplier_item_prices DROP CONSTRAINT supplier_item_prices_active_range_excl");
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

            migrationBuilder.DropCheckConstraint(
                name: "supplier_item_prices_unit_price_check",
                schema: "masterdata",
                table: "supplier_item_prices");

            migrationBuilder.DropCheckConstraint(
                name: "price_list_entries_unit_price_check",
                schema: "masterdata",
                table: "price_list_entries");

            migrationBuilder.DropCheckConstraint(
                name: "payment_terms_discount_check",
                schema: "masterdata",
                table: "payment_terms");

            migrationBuilder.DropCheckConstraint(
                name: "payment_terms_net_days_check",
                schema: "masterdata",
                table: "payment_terms");

            migrationBuilder.AddCheckConstraint(
                name: "supplier_item_prices_unit_price_check",
                schema: "masterdata",
                table: "supplier_item_prices",
                sql: "unit_price >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "price_list_entries_unit_price_check",
                schema: "masterdata",
                table: "price_list_entries",
                sql: "unit_price >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "payment_terms_discount_check",
                schema: "masterdata",
                table: "payment_terms",
                sql: "(discount_days IS NULL AND discount_percent IS NULL) OR (discount_days IS NOT NULL AND discount_percent IS NOT NULL AND discount_days > 0 AND discount_days < net_days)");

            migrationBuilder.AddCheckConstraint(
                name: "payment_terms_net_days_check",
                schema: "masterdata",
                table: "payment_terms",
                sql: "net_days BETWEEN 1 AND 365");
        }
    }
}
