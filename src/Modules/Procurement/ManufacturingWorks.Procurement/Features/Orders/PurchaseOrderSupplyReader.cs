using ManufacturingWorks.Contracts.Procurement;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class PurchaseOrderSupplyReader(ProcurementDbContext database) : IProcurementSupplyReader
{
    private static readonly string[] OpenOrderStatuses =
    [
        PurchaseOrderStatuses.Issued,
        PurchaseOrderStatuses.PartiallyReceived
    ];

    public async Task<IReadOnlyList<ProcurementSupplyLine>> ReadSupply(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly horizonStart,
        DateOnly horizonEnd,
        CancellationToken cancellationToken)
    {
        var rows = await (from line in database.PurchaseOrderLines.AsNoTracking()
                          join order in database.PurchaseOrders.AsNoTracking()
                              on line.PurchaseOrderId equals order.Id
                          where line.TenantId == tenantId
                              && order.TenantId == tenantId
                              && order.LegalEntityId == legalEntityId
                              && OpenOrderStatuses.Contains(order.Status)
                              && line.PromisedDate <= horizonEnd
                              && line.OrderedQuantity - line.ReceivedQuantity - line.CancelledQuantity - line.WaivedQuantity > 0
                          orderby line.PromisedDate < horizonStart ? horizonStart : line.PromisedDate,
                              order.DocumentNumber,
                              line.Id
                          select new
                          {
                              PurchaseOrderId = order.Id,
                              order.DocumentNumber,
                              PurchaseOrderLineId = line.Id,
                              line.ItemId,
                              line.Uom,
                              PromisedDate = line.PromisedDate < horizonStart ? horizonStart : line.PromisedDate,
                              OpenQuantity = line.OrderedQuantity - line.ReceivedQuantity - line.CancelledQuantity - line.WaivedQuantity
                          }).ToListAsync(cancellationToken);

        return rows
            .Select(row => new ProcurementSupplyLine(
                row.PurchaseOrderId,
                row.DocumentNumber,
                row.PurchaseOrderLineId,
                row.ItemId,
                Amounts.RoundQuantity(row.OpenQuantity),
                row.Uom,
                row.PromisedDate))
            .Where(line => line.Quantity > 0)
            .ToList();
    }
}
