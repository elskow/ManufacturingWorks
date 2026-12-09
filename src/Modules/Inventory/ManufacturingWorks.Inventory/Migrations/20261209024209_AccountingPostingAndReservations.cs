using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class AccountingPostingAndReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "accounting_code",
                schema: "inventory",
                table: "stock_postings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "accounting_status",
                schema: "inventory",
                table: "stock_postings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "journal_entry_id",
                schema: "inventory",
                table: "stock_postings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "journal_entry_number",
                schema: "inventory",
                table: "stock_postings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "consumed_quantity",
                schema: "inventory",
                table: "reservations",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "reservation_consumptions",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    remaining_open_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_consumptions", x => x.id);
                    table.ForeignKey(
                        name: "fk_reservation_consumptions_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalSchema: "inventory",
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_consumptions_reservation_id",
                schema: "inventory",
                table: "reservation_consumptions",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_consumptions_tenant_id_idempotency_key",
                schema: "inventory",
                table: "reservation_consumptions",
                columns: new[] { "tenant_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reservation_consumptions_tenant_id_reservation_id",
                schema: "inventory",
                table: "reservation_consumptions",
                columns: new[] { "tenant_id", "reservation_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reservation_consumptions",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "accounting_code",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "accounting_status",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "journal_entry_id",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "journal_entry_number",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "consumed_quantity",
                schema: "inventory",
                table: "reservations");
        }
    }
}
