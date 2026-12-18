using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ManufacturingWorks.Reporting.Migrations
{
    /// <inheritdoc />
    public partial class ReportingKpiDefinitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "reporting");

            migrationBuilder.CreateTable(
                name: "kpi_definitions",
                schema: "reporting",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    formula = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    source_module = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    grain = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    refresh_interval_seconds = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_kpi_definitions", x => x.code);
                });

            migrationBuilder.InsertData(
                schema: "reporting",
                table: "kpi_definitions",
                columns: new[] { "code", "formula", "grain", "refresh_interval_seconds", "source_module", "updated_at", "version" },
                values: new object[,]
                {
                    { "production_yield", "total_output / total_actual_input * 100", "production-order", 300, "Manufacturing", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1 },
                    { "scrap_rate", "scrap_quantity / planned_output_quantity * 100", "production-order-operation", 300, "Manufacturing", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1 },
                    { "supplier_on_time_delivery", "on_time_receipts / posted_receipts * 100", "supplier-month", 300, "Procurement", new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1 }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "kpi_definitions",
                schema: "reporting");
        }
    }
}
