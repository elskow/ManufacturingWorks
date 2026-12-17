using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class PlatformLookupIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_webhook_deliveries_tenant_id_event_id",
                schema: "platform",
                table: "webhook_deliveries",
                columns: new[] { "tenant_id", "event_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sessions_membership_id",
                schema: "platform",
                table: "sessions",
                column: "membership_id");

            migrationBuilder.CreateIndex(
                name: "ix_memberships_user_id_status",
                schema: "platform",
                table: "memberships",
                columns: new[] { "user_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_webhook_deliveries_tenant_id_event_id",
                schema: "platform",
                table: "webhook_deliveries");

            migrationBuilder.DropIndex(
                name: "ix_sessions_membership_id",
                schema: "platform",
                table: "sessions");

            migrationBuilder.DropIndex(
                name: "ix_memberships_user_id_status",
                schema: "platform",
                table: "memberships");
        }
    }
}
