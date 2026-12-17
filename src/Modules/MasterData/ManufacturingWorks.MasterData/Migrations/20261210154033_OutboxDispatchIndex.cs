using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class OutboxDispatchIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_dispatched_at",
                schema: "masterdata",
                table: "outbox_messages");

            migrationBuilder.AddColumn<string>(
                name: "correlation_id",
                schema: "masterdata",
                table: "outbox_messages",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_dispatched_at_occurred_at",
                schema: "masterdata",
                table: "outbox_messages",
                columns: new[] { "dispatched_at", "occurred_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_dispatched_at_occurred_at",
                schema: "masterdata",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "correlation_id",
                schema: "masterdata",
                table: "outbox_messages");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_dispatched_at",
                schema: "masterdata",
                table: "outbox_messages",
                column: "dispatched_at");
        }
    }
}
