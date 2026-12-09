using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class Subledger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bank_statement_lines",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    value_date = table.Column<DateOnly>(type: "date", nullable: false),
                    direction = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    reference = table.Column<string>(type: "character varying(140)", maxLength: 140, nullable: true),
                    matched_document_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    matched_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reconciled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_statement_lines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bank_statements",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    opening_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    closing_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    matched_total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    difference = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_statements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "customer_invoice_lines",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_invoice_lines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "customer_invoices",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    delivery_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    invoice_date = table.Column<DateOnly>(type: "date", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    payment_terms_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    open_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    corrects_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_invoices", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "customer_receipt_allocations",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_receipt_allocations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "customer_receipts",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    bank_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value_date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    unapplied_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_receipts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "idempotency_keys",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idempotency_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_invoice_lines",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    account_role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_invoice_lines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_invoices",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    supplier_invoice_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    purchase_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    goods_receipt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    match_reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    invoice_date = table.Column<DateOnly>(type: "date", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    payment_terms_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    open_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    corrects_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    override_reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_invoices", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_payment_allocations",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_payment_allocations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_payments",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    bank_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    payment_date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_payments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tax_codes",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recoverable = table.Column<bool>(type: "boolean", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_codes", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_tenant_id_bank_statement_id_line_no",
                schema: "accounting",
                table: "bank_statement_lines",
                columns: new[] { "tenant_id", "bank_statement_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_tenant_id_matched_document_type_matche~",
                schema: "accounting",
                table: "bank_statement_lines",
                columns: new[] { "tenant_id", "matched_document_type", "matched_document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_tenant_id_reconciled",
                schema: "accounting",
                table: "bank_statement_lines",
                columns: new[] { "tenant_id", "reconciled" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statements_tenant_id_created_at_id",
                schema: "accounting",
                table: "bank_statements",
                columns: new[] { "tenant_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statements_tenant_id_legal_entity_id_status",
                schema: "accounting",
                table: "bank_statements",
                columns: new[] { "tenant_id", "legal_entity_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoice_lines_tenant_id_customer_invoice_id_line_no",
                schema: "accounting",
                table: "customer_invoice_lines",
                columns: new[] { "tenant_id", "customer_invoice_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoice_lines_tenant_id_item_id",
                schema: "accounting",
                table: "customer_invoice_lines",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoices_tenant_id_created_at_id",
                schema: "accounting",
                table: "customer_invoices",
                columns: new[] { "tenant_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoices_tenant_id_delivery_id",
                schema: "accounting",
                table: "customer_invoices",
                columns: new[] { "tenant_id", "delivery_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoices_tenant_id_legal_entity_id_customer_id_sta~",
                schema: "accounting",
                table: "customer_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "customer_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoices_tenant_id_legal_entity_id_number",
                schema: "accounting",
                table: "customer_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoices_tenant_id_legal_entity_id_status_invoice_~",
                schema: "accounting",
                table: "customer_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "invoice_date" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_receipt_allocations_tenant_id_customer_invoice_id",
                schema: "accounting",
                table: "customer_receipt_allocations",
                columns: new[] { "tenant_id", "customer_invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_receipt_allocations_tenant_id_customer_receipt_id_~",
                schema: "accounting",
                table: "customer_receipt_allocations",
                columns: new[] { "tenant_id", "customer_receipt_id", "customer_invoice_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_receipts_tenant_id_created_at_id",
                schema: "accounting",
                table: "customer_receipts",
                columns: new[] { "tenant_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_receipts_tenant_id_customer_id",
                schema: "accounting",
                table: "customer_receipts",
                columns: new[] { "tenant_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_receipts_tenant_id_legal_entity_id_number",
                schema: "accounting",
                table: "customer_receipts",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_receipts_tenant_id_legal_entity_id_value_date",
                schema: "accounting",
                table: "customer_receipts",
                columns: new[] { "tenant_id", "legal_entity_id", "value_date" });

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_keys_tenant_id_key",
                schema: "accounting",
                table: "idempotency_keys",
                columns: new[] { "tenant_id", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_keys_tenant_id_operation_document_id",
                schema: "accounting",
                table: "idempotency_keys",
                columns: new[] { "tenant_id", "operation", "document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_lines_tenant_id_item_id",
                schema: "accounting",
                table: "supplier_invoice_lines",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_lines_tenant_id_supplier_invoice_id_line_no",
                schema: "accounting",
                table: "supplier_invoice_lines",
                columns: new[] { "tenant_id", "supplier_invoice_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoices_tenant_id_created_at_id",
                schema: "accounting",
                table: "supplier_invoices",
                columns: new[] { "tenant_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoices_tenant_id_legal_entity_id_number",
                schema: "accounting",
                table: "supplier_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoices_tenant_id_legal_entity_id_status_invoice_~",
                schema: "accounting",
                table: "supplier_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "invoice_date" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoices_tenant_id_supplier_id_status",
                schema: "accounting",
                table: "supplier_invoices",
                columns: new[] { "tenant_id", "supplier_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoices_tenant_id_supplier_id_supplier_invoice_nu~",
                schema: "accounting",
                table: "supplier_invoices",
                columns: new[] { "tenant_id", "supplier_id", "supplier_invoice_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payment_allocations_tenant_id_supplier_invoice_id",
                schema: "accounting",
                table: "supplier_payment_allocations",
                columns: new[] { "tenant_id", "supplier_invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payment_allocations_tenant_id_supplier_payment_id_~",
                schema: "accounting",
                table: "supplier_payment_allocations",
                columns: new[] { "tenant_id", "supplier_payment_id", "supplier_invoice_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_tenant_id_created_at_id",
                schema: "accounting",
                table: "supplier_payments",
                columns: new[] { "tenant_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_tenant_id_legal_entity_id_number",
                schema: "accounting",
                table: "supplier_payments",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_tenant_id_legal_entity_id_payment_date",
                schema: "accounting",
                table: "supplier_payments",
                columns: new[] { "tenant_id", "legal_entity_id", "payment_date" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_tenant_id_supplier_id",
                schema: "accounting",
                table: "supplier_payments",
                columns: new[] { "tenant_id", "supplier_id" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_tenant_id_legal_entity_id_code",
                schema: "accounting",
                table: "tax_codes",
                columns: new[] { "tenant_id", "legal_entity_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_tenant_id_legal_entity_id_is_active",
                schema: "accounting",
                table: "tax_codes",
                columns: new[] { "tenant_id", "legal_entity_id", "is_active" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bank_statement_lines",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "bank_statements",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "customer_invoice_lines",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "customer_invoices",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "customer_receipt_allocations",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "customer_receipts",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "idempotency_keys",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "supplier_invoice_lines",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "supplier_invoices",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "supplier_payment_allocations",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "supplier_payments",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "tax_codes",
                schema: "accounting");
        }
    }
}
