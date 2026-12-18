using ManufacturingWorks.Contracts.Procurement;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class PurchaseOrderSupplyReader(ProcurementDbContext database) : IProcurementSupplyReader
{
    private static readonly string[] OpenOrderStatuses =
    [
        PurchaseOrderStatuses.Issued,
        PurchaseOrderStatuses.PartiallyReceived,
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
                          select new
                          {
                              PurchaseOrderId = order.Id,
                              order.DocumentNumber,
                              PurchaseOrderLineId = line.Id,
                              line.ItemId,
                              line.Uom,
                              line.PromisedDate,
                              line.LineNumber,
                              line.OrderedQuantity,
                              line.ReceivedQuantity,
                              line.CancelledQuantity,
                              line.WaivedQuantity,
                          }).ToListAsync(cancellationToken);

        return rows
            .Select(row => new ProcurementSupplyLine(
                row.PurchaseOrderId,
                row.DocumentNumber,
                row.PurchaseOrderLineId,
                row.ItemId,
                Amounts.RoundQuantity(
                    row.OrderedQuantity - row.ReceivedQuantity - row.CancelledQuantity - row.WaivedQuantity),
                row.Uom,
                row.PromisedDate < horizonStart ? horizonStart : row.PromisedDate))
            .Where(line => line.Quantity > 0)
            .OrderBy(line => line.PromisedDate)
            .ThenBy(line => line.DocumentNumber, StringComparer.Ordinal)
            .ThenBy(line => line.PurchaseOrderLineId)
            .ToList();
    }
}
