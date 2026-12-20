using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class WorkCenterCalendars : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "work_center_calendar_days",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_center_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day_of_week = table.Column<int>(type: "integer", nullable: false),
                    capacity_minutes = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_center_calendar_days", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "work_center_calendar_exceptions",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_center_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    capacity_minutes = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    note = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_center_calendar_exceptions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_work_center_calendar_days_tenant_id_work_center_id_day_of_w~",
                schema: "manufacturing",
                table: "work_center_calendar_days",
                columns: new[] { "tenant_id", "work_center_id", "day_of_week" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_center_calendar_exceptions_tenant_id_work_center_id_da~",
                schema: "manufacturing",
                table: "work_center_calendar_exceptions",
                columns: new[] { "tenant_id", "work_center_id", "date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "work_center_calendar_days",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "work_center_calendar_exceptions",
                schema: "manufacturing");
        }
    }
}
