using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class AddBusinessPartners : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "business_partners",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    is_customer = table.Column<bool>(type: "boolean", nullable: false),
                    is_supplier = table.Column<bool>(type: "boolean", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_business_partners", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "payment_terms",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    net_days = table.Column<int>(type: "integer", nullable: false),
                    discount_days = table.Column<int>(type: "integer", nullable: true),
                    discount_percent = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    due_date_rule = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payment_terms", x => x.id);
                    table.CheckConstraint("payment_terms_discount_check", "(discount_days IS NULL AND discount_percent IS NULL) OR (discount_days IS NOT NULL AND discount_percent IS NOT NULL AND discount_days > 0 AND discount_days < net_days)");
                    table.CheckConstraint("payment_terms_due_date_rule_check", "due_date_rule IN ('invoice_date', 'end_of_month')");
                    table.CheckConstraint("payment_terms_net_days_check", "net_days BETWEEN 1 AND 365");
                });

            migrationBuilder.CreateTable(
                name: "partner_addresses",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line1 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    line2 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    city = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    postal_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_addresses", x => x.id);
                    table.CheckConstraint("partner_addresses_registered_default_check", "role <> 'registered' OR is_default = FALSE");
                    table.CheckConstraint("partner_addresses_role_check", "role IN ('billing', 'shipping', 'registered')");
                    table.ForeignKey(
                        name: "fk_partner_addresses_business_partners_partner_id",
                        column: x => x.partner_id,
                        principalSchema: "masterdata",
                        principalTable: "business_partners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "partner_contacts",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_contacts", x => x.id);
                    table.ForeignKey(
                        name: "fk_partner_contacts_business_partners_partner_id",
                        column: x => x.partner_id,
                        principalSchema: "masterdata",
                        principalTable: "business_partners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tax_registrations",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    tax_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    registration_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_registrations", x => x.id);
                    table.CheckConstraint("tax_registrations_tax_type_check", "tax_type IN ('VAT', 'EXCISE', 'OTHER')");
                    table.ForeignKey(
                        name: "fk_tax_registrations_business_partners_partner_id",
                        column: x => x.partner_id,
                        principalSchema: "masterdata",
                        principalTable: "business_partners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "customer_profiles",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    credit_limit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_profiles", x => x.id);
                    table.ForeignKey(
                        name: "fk_customer_profiles_business_partners_partner_id",
                        column: x => x.partner_id,
                        principalSchema: "masterdata",
                        principalTable: "business_partners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_profiles_payment_terms_payment_term_id",
                        column: x => x.payment_term_id,
                        principalSchema: "masterdata",
                        principalTable: "payment_terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "supplier_profiles",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_profiles", x => x.id);
                    table.ForeignKey(
                        name: "fk_supplier_profiles_business_partners_partner_id",
                        column: x => x.partner_id,
                        principalSchema: "masterdata",
                        principalTable: "business_partners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_supplier_profiles_payment_terms_payment_term_id",
                        column: x => x.payment_term_id,
                        principalSchema: "masterdata",
                        principalTable: "payment_terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_business_partners_tenant_id_code",
                schema: "masterdata",
                table: "business_partners",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_profiles_partner_id_legal_entity_id",
                schema: "masterdata",
                table: "customer_profiles",
                columns: new[] { "partner_id", "legal_entity_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_profiles_payment_term_id",
                schema: "masterdata",
                table: "customer_profiles",
                column: "payment_term_id");

            migrationBuilder.CreateIndex(
                name: "ix_partner_addresses_tenant_id_partner_id",
                schema: "masterdata",
                table: "partner_addresses",
                columns: new[] { "tenant_id", "partner_id" });

            migrationBuilder.CreateIndex(
                name: "ux_partner_addresses_default",
                schema: "masterdata",
                table: "partner_addresses",
                columns: new[] { "partner_id", "legal_entity_id", "role" },
                unique: true,
                filter: "is_default");

            migrationBuilder.CreateIndex(
                name: "ix_partner_contacts_partner_id",
                schema: "masterdata",
                table: "partner_contacts",
                column: "partner_id");

            migrationBuilder.CreateIndex(
                name: "ix_payment_terms_tenant_id_code",
                schema: "masterdata",
                table: "payment_terms",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_profiles_partner_id_legal_entity_id",
                schema: "masterdata",
                table: "supplier_profiles",
                columns: new[] { "partner_id", "legal_entity_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_profiles_payment_term_id",
                schema: "masterdata",
                table: "supplier_profiles",
                column: "payment_term_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_registrations_partner_id_country_code_tax_type",
                schema: "masterdata",
                table: "tax_registrations",
                columns: new[] { "partner_id", "country_code", "tax_type" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_profiles",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "partner_addresses",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "partner_contacts",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "supplier_profiles",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "tax_registrations",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "payment_terms",
                schema: "masterdata");

            migrationBuilder.DropTable(
                name: "business_partners",
                schema: "masterdata");
        }
    }
}
