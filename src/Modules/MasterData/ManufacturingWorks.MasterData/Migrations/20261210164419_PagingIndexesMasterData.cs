using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesMasterData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_uoms_tenant_id_id",
                schema: "masterdata",
                table: "uoms",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_registrations_tenant_id_id",
                schema: "masterdata",
                table: "tax_registrations",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_payment_terms_tenant_id_id",
                schema: "masterdata",
                table: "payment_terms",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_contacts_tenant_id_id",
                schema: "masterdata",
                table: "partner_contacts",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_items_tenant_id_id",
                schema: "masterdata",
                table: "items",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_item_categories_tenant_id_id",
                schema: "masterdata",
                table: "item_categories",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_currencies_tenant_id_id",
                schema: "masterdata",
                table: "currencies",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_business_partners_tenant_id_id",
                schema: "masterdata",
                table: "business_partners",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_uoms_tenant_id_id",
                schema: "masterdata",
                table: "uoms");

            migrationBuilder.DropIndex(
                name: "ix_tax_registrations_tenant_id_id",
                schema: "masterdata",
                table: "tax_registrations");

            migrationBuilder.DropIndex(
                name: "ix_payment_terms_tenant_id_id",
                schema: "masterdata",
                table: "payment_terms");

            migrationBuilder.DropIndex(
                name: "ix_partner_contacts_tenant_id_id",
                schema: "masterdata",
                table: "partner_contacts");

            migrationBuilder.DropIndex(
                name: "ix_items_tenant_id_id",
                schema: "masterdata",
                table: "items");

            migrationBuilder.DropIndex(
                name: "ix_item_categories_tenant_id_id",
                schema: "masterdata",
                table: "item_categories");

            migrationBuilder.DropIndex(
                name: "ix_currencies_tenant_id_id",
                schema: "masterdata",
                table: "currencies");

            migrationBuilder.DropIndex(
                name: "ix_business_partners_tenant_id_id",
                schema: "masterdata",
                table: "business_partners");
        }
    }
}
