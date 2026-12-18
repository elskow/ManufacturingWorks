using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class MasterDataPricingAndGuardRails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "purchasing_currency_code",
                schema: "masterdata",
                table: "supplier_profiles",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                schema: "masterdata",
                table: "partner_contacts",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "masterdata",
                table: "partner_contacts",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                schema: "masterdata",
                table: "partner_addresses",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "base_purchase_price",
                schema: "masterdata",
                table: "item_company_settings",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "base_sales_price",
                schema: "masterdata",
                table: "item_company_settings",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_group",
                schema: "masterdata",
                table: "item_company_settings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "default_storage_location_id",
                schema: "masterdata",
                table: "item_company_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "default_warehouse_id",
                schema: "masterdata",
                table: "item_company_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_list_id",
                schema: "masterdata",
                table: "item_company_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purchasing_tax_code",
                schema: "masterdata",
                table: "item_company_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purchasing_uom_code",
                schema: "masterdata",
                table: "item_company_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "receipt_stock_status",
                schema: "masterdata",
                table: "item_company_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sales_tax_code",
                schema: "masterdata",
                table: "item_company_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sales_uom_code",
                schema: "masterdata",
                table: "item_company_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "default_receipt_stock_status",
                schema: "masterdata",
                table: "item_categories",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "available");

            migrationBuilder.AddColumn<string>(
                name: "default_tracking_policy",
                schema: "masterdata",
                table: "item_categories",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "none");

            migrationBuilder.AddColumn<string>(
                name: "credit_limit_reference",
                schema: "masterdata",
                table: "customer_profiles",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_list_id",
                schema: "masterdata",
                table: "customer_profiles",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sales_currency_code",
                schema: "masterdata",
                table: "customer_profiles",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "price_lists",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    currency_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_lists", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_item_prices",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uom_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    currency_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_item_prices", x => x.id);
                    table.CheckConstraint("supplier_item_prices_date_range_check", "effective_to IS NULL OR effective_to >= effective_from");
                    table.CheckConstraint("supplier_item_prices_unit_price_check", "unit_price >= 0");
                    table.ForeignKey(
                        name: "fk_supplier_item_prices_business_partners_supplier_id",
                        column: x => x.supplier_id,
                        principalSchema: "masterdata",
                        principalTable: "business_partners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_supplier_item_prices_items_item_id",
                        column: x => x.item_id,
                        principalSchema: "masterdata",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "price_list_entries",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uom_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_list_entries", x => x.id);
                    table.CheckConstraint("price_list_entries_date_range_check", "effective_to IS NULL OR effective_to >= effective_from");
                    table.CheckConstraint("price_list_entries_unit_price_check", "unit_price >= 0");
                    table.ForeignKey(
                        name: "fk_price_list_entries_items_item_id",
                        column: x => x.item_id,
                        principalSchema: "masterdata",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_price_list_entries_price_lists_price_list_id",
                        column: x => x.price_list_id,
                        principalSchema: "masterdata",
                        principalTable: "price_lists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_profiles_tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles",
                column: "tax_registration_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_profiles_tenant_id_tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles",
                columns: new[] { "tenant_id", "tax_registration_id" });

            migrationBuilder.CreateIndex(
                name: "ix_item_company_settings_price_list_id",
                schema: "masterdata",
                table: "item_company_settings",
                column: "price_list_id");

            migrationBuilder.CreateIndex(
                name: "ix_item_company_settings_tenant_id_price_list_id",
                schema: "masterdata",
                table: "item_company_settings",
                columns: new[] { "tenant_id", "price_list_id" });

            migrationBuilder.AddCheckConstraint(
                name: "item_categories_default_receipt_stock_status_check",
                schema: "masterdata",
                table: "item_categories",
                sql: "default_receipt_stock_status IN ('available', 'quality_hold')");

            migrationBuilder.AddCheckConstraint(
                name: "item_categories_default_tracking_policy_check",
                schema: "masterdata",
                table: "item_categories",
                sql: "default_tracking_policy IN ('none', 'lot', 'serial')");

            migrationBuilder.CreateIndex(
                name: "ix_customer_profiles_price_list_id",
                schema: "masterdata",
                table: "customer_profiles",
                column: "price_list_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_profiles_tenant_id_price_list_id",
                schema: "masterdata",
                table: "customer_profiles",
                columns: new[] { "tenant_id", "price_list_id" });

            migrationBuilder.CreateIndex(
                name: "ix_price_list_entries_item_id",
                schema: "masterdata",
                table: "price_list_entries",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_list_entries_price_list_id",
                schema: "masterdata",
                table: "price_list_entries",
                column: "price_list_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_list_entries_tenant_id_id",
                schema: "masterdata",
                table: "price_list_entries",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_price_list_entries_tenant_id_price_list_id_item_id_is_activ~",
                schema: "masterdata",
                table: "price_list_entries",
                columns: new[] { "tenant_id", "price_list_id", "item_id", "is_active", "effective_from" });

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_tenant_id_id",
                schema: "masterdata",
                table: "price_lists",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_tenant_id_legal_entity_id_code",
                schema: "masterdata",
                table: "price_lists",
                columns: new[] { "tenant_id", "legal_entity_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_tenant_id_legal_entity_id_is_active",
                schema: "masterdata",
                table: "price_lists",
                columns: new[] { "tenant_id", "legal_entity_id", "is_active" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_item_prices_item_id",
                schema: "masterdata",
                table: "supplier_item_prices",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_item_prices_supplier_id",
                schema: "masterdata",
                table: "supplier_item_prices",
                column: "supplier_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_item_prices_tenant_id_id",
                schema: "masterdata",
                table: "supplier_item_prices",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_item_prices_tenant_id_legal_entity_id_supplier_id_~",
                schema: "masterdata",
                table: "supplier_item_prices",
                columns: new[] { "tenant_id", "legal_entity_id", "supplier_id", "item_id", "is_active", "effective_from" });

            migrationBuilder.AddForeignKey(
                name: "fk_customer_profiles_price_lists_price_list_id",
                schema: "masterdata",
                table: "customer_profiles",
                column: "price_list_id",
                principalSchema: "masterdata",
                principalTable: "price_lists",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_item_company_settings_price_lists_price_list_id",
                schema: "masterdata",
                table: "item_company_settings",
                column: "price_list_id",
                principalSchema: "masterdata",
                principalTable: "price_lists",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_supplier_profiles_tax_registrations_tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles",
                column: "tax_registration_id",
                principalSchema: "masterdata",
                principalTable: "tax_registrations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_customer_profiles_price_lists_price_list_id",
                schema: "masterdata",
                table: "customer_profiles");

            migrationBuilder.DropForeignKey(
                name: "fk_item_company_settings_price_lists_price_list_id",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropForeignKey(
                name: "fk_supplier_profiles_tax_registrations_tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles");

            migrationBuilder.DropTable(
                name: "price_list_entries",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "supplier_item_prices",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "price_lists",
                schema: "masterdata");

            migrationBuilder.DropIndex(
                name: "ix_supplier_profiles_tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles");

            migrationBuilder.DropIndex(
                name: "ix_supplier_profiles_tenant_id_tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles");

            migrationBuilder.DropIndex(
                name: "ix_item_company_settings_price_list_id",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropIndex(
                name: "ix_item_company_settings_tenant_id_price_list_id",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropCheckConstraint(
                name: "item_categories_default_receipt_stock_status_check",
                schema: "masterdata",
                table: "item_categories");

            migrationBuilder.DropCheckConstraint(
                name: "item_categories_default_tracking_policy_check",
                schema: "masterdata",
                table: "item_categories");

            migrationBuilder.DropIndex(
                name: "ix_customer_profiles_price_list_id",
                schema: "masterdata",
                table: "customer_profiles");

            migrationBuilder.DropIndex(
                name: "ix_customer_profiles_tenant_id_price_list_id",
                schema: "masterdata",
                table: "customer_profiles");

            migrationBuilder.DropColumn(
                name: "purchasing_currency_code",
                schema: "masterdata",
                table: "supplier_profiles");

            migrationBuilder.DropColumn(
                name: "tax_registration_id",
                schema: "masterdata",
                table: "supplier_profiles");

            migrationBuilder.DropColumn(
                name: "is_active",
                schema: "masterdata",
                table: "partner_contacts");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "masterdata",
                table: "partner_contacts");

            migrationBuilder.DropColumn(
                name: "is_active",
                schema: "masterdata",
                table: "partner_addresses");

            migrationBuilder.DropColumn(
                name: "base_purchase_price",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "base_sales_price",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "buyer_group",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "default_storage_location_id",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "default_warehouse_id",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "price_list_id",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "purchasing_tax_code",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "purchasing_uom_code",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "receipt_stock_status",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "sales_tax_code",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "sales_uom_code",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "default_receipt_stock_status",
                schema: "masterdata",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "default_tracking_policy",
                schema: "masterdata",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "credit_limit_reference",
                schema: "masterdata",
                table: "customer_profiles");

            migrationBuilder.DropColumn(
                name: "price_list_id",
                schema: "masterdata",
                table: "customer_profiles");

            migrationBuilder.DropColumn(
                name: "sales_currency_code",
                schema: "masterdata",
                table: "customer_profiles");
        }
    }
}
