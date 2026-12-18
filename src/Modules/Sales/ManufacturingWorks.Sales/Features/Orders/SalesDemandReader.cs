using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

public sealed class SalesDemandReader(SalesDbContext database) : ISalesDemandReader
{
    private static readonly string[] OpenOrderStatuses =
    [
        SalesOrderStatuses.Confirmed,
        SalesOrderStatuses.PartiallyReserved,
        SalesOrderStatuses.Reserved,
        SalesOrderStatuses.PartiallyDelivered,
        SalesOrderStatuses.PartiallyInvoiced,
    ];

    public async Task<IReadOnlyList<SalesDemandLine>> ReadDemand(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly horizonStart,
        DateOnly horizonEnd,
        CancellationToken cancellationToken)
    {
        var rows = await (from line in database.SalesOrderLines.AsNoTracking()
                          join order in database.SalesOrders.AsNoTracking()
                              on line.SalesOrderId equals order.Id
                          where line.TenantId == tenantId
                              && order.TenantId == tenantId
                              && order.LegalEntityId == legalEntityId
                              && OpenOrderStatuses.Contains(order.Status)
                              && line.RequiredDate <= horizonEnd
                          select new
                          {
                              SalesOrderId = order.Id,
                              order.DocumentNumber,
                              SalesOrderLineId = line.Id,
                              line.ItemId,
                              line.Uom,
                              line.RequiredDate,
                              line.LineNumber,
                              line.OrderedQuantity,
                              line.DeliveredQuantity,
                              line.CancelledQuantity,
                          }).ToListAsync(cancellationToken);

        return rows
            .Select(row => new SalesDemandLine(
                row.SalesOrderId,
                row.DocumentNumber,
                row.SalesOrderLineId,
                row.ItemId,
                Amounts.RoundQuantity(row.OrderedQuantity - row.DeliveredQuantity - row.CancelledQuantity),
                row.Uom,
                row.RequiredDate < horizonStart ? horizonStart : row.RequiredDate))
            .Where(line => line.Quantity > 0)
            .OrderBy(line => line.RequiredDate)
            .ThenBy(line => line.DocumentNumber, StringComparer.Ordinal)
            .ThenBy(line => line.SalesOrderLineId)
            .ToList();
    }
}
