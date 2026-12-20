using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class SalesInboxGoodsIssue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sales_inbox_messages",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    failure_code = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_inbox_messages", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sales_inbox_messages_module_occurred_at_event_id",
                schema: "sales",
                table: "sales_inbox_messages",
                columns: new[] { "module", "occurred_at", "event_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_inbox_messages_tenant_id_module_event_id",
                schema: "sales",
                table: "sales_inbox_messages",
                columns: new[] { "tenant_id", "module", "event_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sales_inbox_messages",
                schema: "sales");
        }
    }
}
