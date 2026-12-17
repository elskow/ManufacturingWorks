using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class AlignDocumentSeriesPrefixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE platform.document_series AS ds
                SET prefix = v.new_prefix
                FROM (VALUES
                    ('Procurement', 'purchase_requisition', 'PUR', 'PRQ'),
                    ('Procurement', 'purchase_order', 'PUR', 'PO'),
                    ('Procurement', 'purchase_return', 'PUR', 'PRT'),
                    ('Inventory', 'goods_receipt', 'GOO', 'GRN'),
                    ('Inventory', 'goods_issue', 'GOO', 'GIN'),
                    ('Inventory', 'stock_transfer', 'STO', 'TRF'),
                    ('Inventory', 'stock_adjustment', 'STO', 'ADJ'),
                    ('Sales', 'sales_order', 'SAL', 'SO'),
                    ('Sales', 'sales_return', 'SAL', 'SRT')
                ) AS v(module, document_type, old_prefix, new_prefix)
                WHERE ds.module = v.module
                  AND ds.document_type = v.document_type
                  AND ds.prefix = v.old_prefix;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE platform.document_series AS ds
                SET prefix = v.old_prefix
                FROM (VALUES
                    ('Procurement', 'purchase_requisition', 'PUR', 'PRQ'),
                    ('Procurement', 'purchase_order', 'PUR', 'PO'),
                    ('Procurement', 'purchase_return', 'PUR', 'PRT'),
                    ('Inventory', 'goods_receipt', 'GOO', 'GRN'),
                    ('Inventory', 'goods_issue', 'GOO', 'GIN'),
                    ('Inventory', 'stock_transfer', 'STO', 'TRF'),
                    ('Inventory', 'stock_adjustment', 'STO', 'ADJ'),
                    ('Sales', 'sales_order', 'SAL', 'SO'),
                    ('Sales', 'sales_return', 'SAL', 'SRT')
                ) AS v(module, document_type, old_prefix, new_prefix)
                WHERE ds.module = v.module
                  AND ds.document_type = v.document_type
                  AND ds.prefix = v.new_prefix;
                """);
        }
    }
}
