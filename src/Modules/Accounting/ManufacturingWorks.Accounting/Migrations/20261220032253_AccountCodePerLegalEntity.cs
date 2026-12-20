using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class AccountCodePerLegalEntity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_accounts_tenant_id_code",
                schema: "accounting",
                table: "accounts");

            migrationBuilder.CreateIndex(
                name: "ix_accounts_tenant_id_legal_entity_id_code",
                schema: "accounting",
                table: "accounts",
                columns: new[] { "tenant_id", "legal_entity_id", "code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_accounts_tenant_id_legal_entity_id_code",
                schema: "accounting",
                table: "accounts");

            migrationBuilder.CreateIndex(
                name: "ix_accounts_tenant_id_code",
                schema: "accounting",
                table: "accounts",
                columns: new[] { "tenant_id", "code" },
                unique: true);
        }
    }
}
