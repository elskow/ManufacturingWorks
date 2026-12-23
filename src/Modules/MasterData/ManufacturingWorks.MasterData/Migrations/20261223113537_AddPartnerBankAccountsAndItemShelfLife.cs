using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class AddPartnerBankAccountsAndItemShelfLife : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "shelf_life_days",
                schema: "masterdata",
                table: "items",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "business_partner_bank_accounts",
                schema: "masterdata",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    bank_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    account_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    account_holder_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    branch = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    swift_code = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    currency_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_business_partner_bank_accounts", x => x.id);
                    table.ForeignKey(
                        name: "fk_business_partner_bank_accounts_business_partners_partner_id",
                        column: x => x.partner_id,
                        principalSchema: "masterdata",
                        principalTable: "business_partners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "items_shelf_life_days_check",
                schema: "masterdata",
                table: "items",
                sql: "shelf_life_days IS NULL OR (shelf_life_days BETWEEN 1 AND 36500)");

            migrationBuilder.CreateIndex(
                name: "ix_business_partner_bank_accounts_partner_id",
                schema: "masterdata",
                table: "business_partner_bank_accounts",
                column: "partner_id");

            migrationBuilder.CreateIndex(
                name: "ix_business_partner_bank_accounts_tenant_id_id",
                schema: "masterdata",
                table: "business_partner_bank_accounts",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_business_partner_bank_accounts_tenant_id_partner_id_id",
                schema: "masterdata",
                table: "business_partner_bank_accounts",
                columns: new[] { "tenant_id", "partner_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_business_partner_bank_accounts_active_account",
                schema: "masterdata",
                table: "business_partner_bank_accounts",
                columns: new[] { "tenant_id", "partner_id", "account_number" },
                unique: true,
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "ux_business_partner_bank_accounts_primary",
                schema: "masterdata",
                table: "business_partner_bank_accounts",
                columns: new[] { "tenant_id", "partner_id" },
                unique: true,
                filter: "is_active AND is_primary");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "business_partner_bank_accounts",
                schema: "masterdata");

            migrationBuilder.DropCheckConstraint(
                name: "items_shelf_life_days_check",
                schema: "masterdata",
                table: "items");

            migrationBuilder.DropColumn(
                name: "shelf_life_days",
                schema: "masterdata",
                table: "items");
        }
    }
}
