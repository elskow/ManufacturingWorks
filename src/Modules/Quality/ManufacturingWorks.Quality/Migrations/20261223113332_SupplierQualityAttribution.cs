using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class SupplierQualityAttribution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "purchase_order_id",
                schema: "quality",
                table: "nonconformances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purchase_order_number",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "supplier_code",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "supplier_id",
                schema: "quality",
                table: "nonconformances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "supplier_name",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_purchase_order",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "purchase_order_id" });

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_supplier",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "legal_entity_id", "supplier_id", "detected_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_nonconformances_purchase_order",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropIndex(
                name: "ix_nonconformances_supplier",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "purchase_order_id",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "purchase_order_number",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "supplier_code",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "supplier_id",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "supplier_name",
                schema: "quality",
                table: "nonconformances");
        }
    }
}
