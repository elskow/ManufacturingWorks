using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class LedgerImmutabilityTrigger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION inventory.stock_ledger_entries_immutable() RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION 'stock ledger entries are immutable' USING ERRCODE = 'raise_exception';
                END;
                $$
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER stock_ledger_entries_immutable_trigger
                BEFORE UPDATE OR DELETE ON inventory.stock_ledger_entries
                FOR EACH ROW EXECUTE FUNCTION inventory.stock_ledger_entries_immutable()
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS stock_ledger_entries_immutable_trigger ON inventory.stock_ledger_entries");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS inventory.stock_ledger_entries_immutable()");
        }
    }
}
