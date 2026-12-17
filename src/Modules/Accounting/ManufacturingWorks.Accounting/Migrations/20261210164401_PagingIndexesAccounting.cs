using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesAccounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_tenant_id_id",
                schema: "accounting",
                table: "tax_codes",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_accounts_tenant_id_id",
                schema: "accounting",
                table: "accounts",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tax_codes_tenant_id_id",
                schema: "accounting",
                table: "tax_codes");

            migrationBuilder.DropIndex(
                name: "ix_accounts_tenant_id_id",
                schema: "accounting",
                table: "accounts");
        }
    }
}
