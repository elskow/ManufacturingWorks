using ManufacturingWorks.Contracts.Accounting;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class SupplierInvoiceReader(AccountingDbContext database) : ISupplierInvoiceReader
{
    public async Task<SupplierInvoiceForMatching?> GetForMatching(
        Guid tenantId,
        Guid supplierInvoiceId,
        CancellationToken cancellationToken)
    {
        var invoice = await database.SupplierInvoices
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == supplierInvoiceId,
                cancellationToken);

        if (invoice is null)
        {
            return null;
        }

        var lines = await database.SupplierInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .Select(x => new SupplierInvoiceMatchLineSource(x.ItemId, x.Quantity, x.UnitPrice, x.Uom, x.Id))
            .ToListAsync(cancellationToken);

        return new SupplierInvoiceForMatching(
            invoice.Id,
            invoice.SupplierInvoiceNumber,
            invoice.LegalEntityId,
            invoice.SupplierId,
            invoice.PurchaseOrderId,
            invoice.GoodsReceiptId,
            invoice.Currency,
            invoice.InvoiceDate,
            lines);
    }
}
