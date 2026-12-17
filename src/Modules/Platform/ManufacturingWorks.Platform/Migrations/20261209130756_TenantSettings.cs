using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class TenantSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tenant_settings",
                schema: "platform",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    mfa_policy = table.Column<string>(type: "text", nullable: false),
                    default_time_zone = table.Column<string>(type: "text", nullable: false),
                    access_token_minutes = table.Column<int>(type: "integer", nullable: false),
                    refresh_token_hours = table.Column<int>(type: "integer", nullable: false),
                    idle_timeout_minutes = table.Column<int>(type: "integer", nullable: false),
                    attachment_mime_allowlist = table.Column<string[]>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant_settings", x => x.tenant_id);
                });

            migrationBuilder.Sql(
                """
                INSERT INTO platform.tenant_settings
                    (tenant_id, version, mfa_policy, default_time_zone, access_token_minutes, refresh_token_hours, idle_timeout_minutes, attachment_mime_allowlist)
                SELECT id, 1, 'optional', time_zone, 15, 8, 30, ARRAY['application/pdf', 'image/png', 'image/jpeg']
                FROM platform.tenants
                ON CONFLICT (tenant_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tenant_settings",
                schema: "platform");
        }
    }
}
