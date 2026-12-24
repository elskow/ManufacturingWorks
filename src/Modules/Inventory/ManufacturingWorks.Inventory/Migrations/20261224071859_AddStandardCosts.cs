using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class AddStandardCosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "variance_accounting_code",
                schema: "inventory",
                table: "stock_postings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "variance_accounting_event_type",
                schema: "inventory",
                table: "stock_postings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "variance_accounting_status",
                schema: "inventory",
                table: "stock_postings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "not_applicable");

            migrationBuilder.AddColumn<Guid>(
                name: "variance_journal_entry_id",
                schema: "inventory",
                table: "stock_postings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "variance_journal_entry_number",
                schema: "inventory",
                table: "stock_postings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "variance_value",
                schema: "inventory",
                table: "stock_postings",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "standard_costs",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_standard_costs", x => x.id);
                    table.CheckConstraint("ck_standard_costs_unit_cost", "unit_cost >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_standard_costs_tenant_id_legal_entity_id_item_id",
                schema: "inventory",
                table: "standard_costs",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "standard_costs",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "variance_accounting_code",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "variance_accounting_event_type",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "variance_accounting_status",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "variance_journal_entry_id",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "variance_journal_entry_number",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "variance_value",
                schema: "inventory",
                table: "stock_postings");
        }
    }
}
