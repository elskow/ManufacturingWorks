using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Procurement.Migrations
{
    /// <inheritdoc />
    public partial class ProcurementReceiptReturnLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "procurement",
                table: "purchase_return_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "procurement",
                table: "purchase_return_lines",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<string>(
                name: "close_reason",
                schema: "procurement",
                table: "purchase_orders",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "request_fingerprint",
                schema: "procurement",
                table: "idempotency_keys",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "procurement",
                table: "purchase_return_lines");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "procurement",
                table: "purchase_return_lines");

            migrationBuilder.DropColumn(
                name: "close_reason",
                schema: "procurement",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "request_fingerprint",
                schema: "procurement",
                table: "idempotency_keys");
        }
    }
}
