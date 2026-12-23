using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryOwnershipIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "from_owner_party_id",
                schema: "inventory",
                table: "stock_transfer_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "from_ownership",
                schema: "inventory",
                table: "stock_transfer_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<Guid>(
                name: "to_owner_party_id",
                schema: "inventory",
                table: "stock_transfer_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "to_ownership",
                schema: "inventory",
                table: "stock_transfer_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_disposition_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "inventory",
                table: "stock_disposition_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_adjustment_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "inventory",
                table: "stock_adjustment_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "inventory",
                table: "reservations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "inventory",
                table: "reservations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");

            migrationBuilder.AddColumn<string>(
                name: "request_fingerprint",
                schema: "inventory",
                table: "posting_keys",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_party_id",
                schema: "inventory",
                table: "cycle_count_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership",
                schema: "inventory",
                table: "cycle_count_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "owned");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "from_owner_party_id",
                schema: "inventory",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "from_ownership",
                schema: "inventory",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "to_owner_party_id",
                schema: "inventory",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "to_ownership",
                schema: "inventory",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_disposition_lines");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "inventory",
                table: "stock_disposition_lines");

            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "inventory",
                table: "stock_adjustment_lines");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "inventory",
                table: "stock_adjustment_lines");

            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "inventory",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "inventory",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "request_fingerprint",
                schema: "inventory",
                table: "posting_keys");

            migrationBuilder.DropColumn(
                name: "owner_party_id",
                schema: "inventory",
                table: "cycle_count_lines");

            migrationBuilder.DropColumn(
                name: "ownership",
                schema: "inventory",
                table: "cycle_count_lines");
        }
    }
}
