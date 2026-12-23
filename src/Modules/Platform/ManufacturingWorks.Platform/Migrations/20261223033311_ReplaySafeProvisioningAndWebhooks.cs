using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class ReplaySafeProvisioningAndWebhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "failure_reason",
                schema: "platform",
                table: "webhook_dispatch_marks",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "outcome",
                schema: "platform",
                table: "webhook_dispatch_marks",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "evaluated");

            migrationBuilder.CreateTable(
                name: "outbox_leases",
                schema: "platform",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    leased_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_leases", x => new { x.tenant_id, x.module, x.event_id });
                });

            migrationBuilder.CreateTable(
                name: "processed_events",
                schema: "platform",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consumer = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_processed_events", x => new { x.tenant_id, x.consumer, x.event_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_leases_lease_until",
                schema: "platform",
                table: "outbox_leases",
                column: "lease_until");

            migrationBuilder.CreateIndex(
                name: "ix_processed_events_processed_at",
                schema: "platform",
                table: "processed_events",
                column: "processed_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbox_leases",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "processed_events",
                schema: "platform");

            migrationBuilder.DropColumn(
                name: "failure_reason",
                schema: "platform",
                table: "webhook_dispatch_marks");

            migrationBuilder.DropColumn(
                name: "outcome",
                schema: "platform",
                table: "webhook_dispatch_marks");
        }
    }
}
