using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotationRevisionsAndOrderAmendments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "current_revision_id",
                schema: "sales",
                table: "quotations",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "request_fingerprint",
                schema: "sales",
                table: "idempotency_keys",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "quotation_revisions",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quotation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_number = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    quotation_date = table.Column<DateOnly>(type: "date", nullable: false),
                    requested_delivery_date = table.Column<DateOnly>(type: "date", nullable: false),
                    validity_end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    total_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    rejection_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    rejected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quotation_revisions", x => x.id);
                    table.ForeignKey(
                        name: "fk_quotation_revisions_quotations_quotation_id",
                        column: x => x.quotation_id,
                        principalSchema: "sales",
                        principalTable: "quotations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sales_order_amendments",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_version = table.Column<int>(type: "integer", nullable: false),
                    previous_order_version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    previous_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    previous_total_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    total_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    lines_json = table.Column<string>(type: "jsonb", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_order_amendments", x => x.id);
                    table.ForeignKey(
                        name: "fk_sales_order_amendments_sales_orders_sales_order_id",
                        column: x => x.sales_order_id,
                        principalSchema: "sales",
                        principalTable: "sales_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "quotation_revision_lines",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    price_source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    price_reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    discount_percent = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    applied_max_discount_percent = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    discount_override_actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    discount_override_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    line_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quotation_revision_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_quotation_revision_lines_quotation_revisions_revision_id",
                        column: x => x.revision_id,
                        principalSchema: "sales",
                        principalTable: "quotation_revisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql(
                """
                INSERT INTO sales.quotation_revisions (
                    id, tenant_id, quotation_id, revision_number, version, status,
                    quotation_date, requested_delivery_date, validity_end_date, currency, total_amount,
                    accepted_at, rejection_reason, rejected_at, created_by, created_at, updated_at)
                SELECT
                    md5('quotation-revision:' || q.id::text)::uuid,
                    q.tenant_id, q.id, 1, 1, q.status,
                    q.quotation_date, q.requested_delivery_date, q.validity_end_date, q.currency, q.total_amount,
                    q.accepted_at, q.rejection_reason, q.rejected_at, q.created_by, q.created_at, q.updated_at
                FROM sales.quotations q;

                UPDATE sales.quotations q
                SET current_revision_id = md5('quotation-revision:' || q.id::text)::uuid;

                INSERT INTO sales.quotation_revision_lines (
                    id, tenant_id, revision_id, line_number, item_id, quantity, uom,
                    unit_price, price_source, price_reference_id, discount_percent, applied_max_discount_percent,
                    discount_override_actor_id, discount_override_reason, currency, line_amount)
                SELECT
                    md5('quotation-revision-line:' || l.id::text)::uuid,
                    l.tenant_id, md5('quotation-revision:' || l.quotation_id::text)::uuid,
                    l.line_number, l.item_id, l.quantity, l.uom,
                    l.unit_price, l.price_source, l.price_reference_id, l.discount_percent, l.applied_max_discount_percent,
                    l.discount_override_actor_id, l.discount_override_reason, l.currency, l.line_amount
                FROM sales.quotation_lines l;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_quotations_tenant_id_current_revision_id",
                schema: "sales",
                table: "quotations",
                columns: new[] { "tenant_id", "current_revision_id" });

            migrationBuilder.CreateIndex(
                name: "ix_quotation_revision_lines_revision_id",
                schema: "sales",
                table: "quotation_revision_lines",
                column: "revision_id");

            migrationBuilder.CreateIndex(
                name: "ix_quotation_revision_lines_tenant_id_revision_id",
                schema: "sales",
                table: "quotation_revision_lines",
                columns: new[] { "tenant_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "ix_quotation_revision_lines_tenant_id_revision_id_line_number",
                schema: "sales",
                table: "quotation_revision_lines",
                columns: new[] { "tenant_id", "revision_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_quotation_revisions_quotation_id",
                schema: "sales",
                table: "quotation_revisions",
                column: "quotation_id");

            migrationBuilder.CreateIndex(
                name: "ix_quotation_revisions_tenant_id_quotation_id",
                schema: "sales",
                table: "quotation_revisions",
                columns: new[] { "tenant_id", "quotation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_quotation_revisions_tenant_id_quotation_id_revision_number",
                schema: "sales",
                table: "quotation_revisions",
                columns: new[] { "tenant_id", "quotation_id", "revision_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_amendments_sales_order_id",
                schema: "sales",
                table: "sales_order_amendments",
                column: "sales_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_amendments_tenant_id_sales_order_id_created_at",
                schema: "sales",
                table: "sales_order_amendments",
                columns: new[] { "tenant_id", "sales_order_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_amendments_tenant_id_sales_order_id_order_versi~",
                schema: "sales",
                table: "sales_order_amendments",
                columns: new[] { "tenant_id", "sales_order_id", "order_version" },
                unique: true);

            migrationBuilder.DropTable(
                name: "quotation_lines",
                schema: "sales");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "quotation_revision_lines",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "sales_order_amendments",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "quotation_revisions",
                schema: "sales");

            migrationBuilder.DropIndex(
                name: "ix_quotations_tenant_id_current_revision_id",
                schema: "sales",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "current_revision_id",
                schema: "sales",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "request_fingerprint",
                schema: "sales",
                table: "idempotency_keys");

            migrationBuilder.CreateTable(
                name: "quotation_lines",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    applied_max_discount_percent = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    discount_override_actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    discount_override_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    discount_percent = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    price_reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    price_source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    quotation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quotation_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_quotation_lines_quotations_quotation_id",
                        column: x => x.quotation_id,
                        principalSchema: "sales",
                        principalTable: "quotations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_quotation_lines_quotation_id",
                schema: "sales",
                table: "quotation_lines",
                column: "quotation_id");

            migrationBuilder.CreateIndex(
                name: "ix_quotation_lines_tenant_id_quotation_id_line_number",
                schema: "sales",
                table: "quotation_lines",
                columns: new[] { "tenant_id", "quotation_id", "line_number" },
                unique: true);
        }
    }
}
