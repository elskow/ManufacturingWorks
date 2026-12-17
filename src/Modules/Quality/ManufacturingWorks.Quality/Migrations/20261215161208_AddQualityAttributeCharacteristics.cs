using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class AddQualityAttributeCharacteristics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "upper_limit",
                schema: "quality",
                table: "inspection_characteristics",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AlterColumn<decimal>(
                name: "lower_limit",
                schema: "quality",
                table: "inspection_characteristics",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AddColumn<string>(
                name: "characteristic_type",
                schema: "quality",
                table: "inspection_characteristics",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "numeric");

            migrationBuilder.AddColumn<Guid>(
                name: "inventory_disposition_id",
                schema: "quality",
                table: "dispositions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "inventory_posting_id",
                schema: "quality",
                table: "dispositions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reversed_at",
                schema: "quality",
                table: "dispositions",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "characteristic_type",
                schema: "quality",
                table: "inspection_characteristics");

            migrationBuilder.DropColumn(
                name: "inventory_disposition_id",
                schema: "quality",
                table: "dispositions");

            migrationBuilder.DropColumn(
                name: "inventory_posting_id",
                schema: "quality",
                table: "dispositions");

            migrationBuilder.DropColumn(
                name: "reversed_at",
                schema: "quality",
                table: "dispositions");

            migrationBuilder.AlterColumn<decimal>(
                name: "upper_limit",
                schema: "quality",
                table: "inspection_characteristics",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "lower_limit",
                schema: "quality",
                table: "inspection_characteristics",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);
        }
    }
}
