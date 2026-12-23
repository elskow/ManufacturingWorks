using ManufacturingWorks.Contracts.Procurement;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class PurchaseOrderReferenceReader(ProcurementDbContext database) : IPurchaseOrderReferenceReader
{
    public async Task<PurchaseOrderReference?> FindByPurchaseOrder(
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        return await database.PurchaseOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == purchaseOrderId)
            .Select(x => new PurchaseOrderReference(
                x.Id,
                x.SupplierId,
                x.LegalEntityId,
                x.DocumentNumber))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<PurchaseOrderReference?> FindByGoodsReceipt(
        Guid tenantId,
        Guid goodsReceiptId,
        CancellationToken cancellationToken)
    {
        return await (from receipt in database.GoodsReceipts.AsNoTracking()
                      join order in database.PurchaseOrders.AsNoTracking()
                          on receipt.PurchaseOrderId equals order.Id
                      where receipt.TenantId == tenantId
                          && receipt.Id == goodsReceiptId
                          && order.TenantId == tenantId
                      select new PurchaseOrderReference(
                          order.Id,
                          order.SupplierId,
                          order.LegalEntityId,
                          order.DocumentNumber))
            .FirstOrDefaultAsync(cancellationToken);
    }
}
