using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class NonconformanceLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "containment",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "due_date",
                schema: "quality",
                table: "nonconformances",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "owner_id",
                schema: "quality",
                table: "nonconformances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "severity",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "major");

            migrationBuilder.AddColumn<string>(
                name: "source_type",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "other");

            migrationBuilder.AddColumn<string>(
                name: "void_reason",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "voided_at",
                schema: "quality",
                table: "nonconformances",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_lifecycle_filters",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "legal_entity_id", "severity", "source_type" });

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_owner",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "owner_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_nonconformances_lifecycle_filters",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropIndex(
                name: "ix_nonconformances_owner",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "containment",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "due_date",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "owner_id",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "severity",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "source_type",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "void_reason",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "voided_at",
                schema: "quality",
                table: "nonconformances");
        }
    }
}
