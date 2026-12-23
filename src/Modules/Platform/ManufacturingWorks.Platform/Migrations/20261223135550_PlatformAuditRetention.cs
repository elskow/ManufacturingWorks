using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAuditRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "audit_retention_years",
                schema: "platform",
                table: "tenant_settings",
                type: "integer",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.AddCheckConstraint(
                name: "tenant_settings_audit_retention_years_check",
                schema: "platform",
                table: "tenant_settings",
                sql: "audit_retention_years BETWEEN 1 AND 30");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "tenant_settings_audit_retention_years_check",
                schema: "platform",
                table: "tenant_settings");

            migrationBuilder.DropColumn(
                name: "audit_retention_years",
                schema: "platform",
                table: "tenant_settings");
        }
    }
}
