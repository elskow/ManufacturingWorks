using ManufacturingWorks.Contracts.Procurement;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class OpenPurchaseOrderLineReader(ProcurementDbContext database) : IOpenPurchaseOrderLineReader
{
    private static readonly string[] OpenStatuses =
    [
        PurchaseOrderStatuses.Draft,
        PurchaseOrderStatuses.Submitted,
        PurchaseOrderStatuses.PendingApproval,
        PurchaseOrderStatuses.Approved,
        PurchaseOrderStatuses.Issued,
        PurchaseOrderStatuses.PartiallyReceived,
        PurchaseOrderStatuses.FullyReceived,
    ];

    public Task<bool> HasOpenLines(Guid tenantId, Guid itemId, CancellationToken cancellationToken) =>
        (from line in database.PurchaseOrderLines.AsNoTracking()
         join order in database.PurchaseOrders.AsNoTracking()
             on line.PurchaseOrderId equals order.Id
         where line.TenantId == tenantId
             && order.TenantId == tenantId
             && line.ItemId == itemId
             && OpenStatuses.Contains(order.Status)
         select line.Id).AnyAsync(cancellationToken);
}
