using ManufacturingWorks.Contracts.Sales;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

public sealed class OpenSalesOrderLineReader(SalesDbContext database) : IOpenSalesOrderLineReader
{
    private static readonly string[] OpenStatuses =
    [
        SalesOrderStatuses.Draft,
        SalesOrderStatuses.Confirmed,
        SalesOrderStatuses.PartiallyReserved,
        SalesOrderStatuses.Reserved,
        SalesOrderStatuses.PartiallyDelivered,
        SalesOrderStatuses.Delivered,
        SalesOrderStatuses.PartiallyInvoiced,
        SalesOrderStatuses.Invoiced,
    ];

    public Task<bool> HasOpenLines(Guid tenantId, Guid itemId, CancellationToken cancellationToken) =>
        (from line in database.SalesOrderLines.AsNoTracking()
         join order in database.SalesOrders.AsNoTracking()
             on line.SalesOrderId equals order.Id
         where line.TenantId == tenantId
             && order.TenantId == tenantId
             && line.ItemId == itemId
             && OpenStatuses.Contains(order.Status)
         select line.Id).AnyAsync(cancellationToken);
}
