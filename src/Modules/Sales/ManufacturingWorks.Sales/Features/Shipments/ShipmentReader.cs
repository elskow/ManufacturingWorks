using ManufacturingWorks.Contracts.Sales;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

public sealed class ShipmentReader(SalesDbContext database) : IShipmentReader
{
    public async Task<IReadOnlyList<ShipmentSummary>> ReadShipments(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset? shippedFrom,
        DateTimeOffset? shippedTo,
        CancellationToken cancellationToken)
    {
        var query = database.Shipments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId);

        if (shippedFrom is { } from)
        {
            query = query.Where(x => x.ShippedAt >= from);
        }

        if (shippedTo is { } to)
        {
            query = query.Where(x => x.ShippedAt <= to);
        }

        var rows = await (
                from shipment in query
                join delivery in database.DeliveryRequests.AsNoTracking() on shipment.DeliveryRequestId equals delivery.Id
                join proof in database.ProofsOfDelivery.AsNoTracking() on shipment.Id equals proof.ShipmentId into proofs
                from proof in proofs.DefaultIfEmpty()
                orderby shipment.ShippedAt descending, shipment.CreatedAt descending, shipment.Id descending
                select new ShipmentSummary(
                    shipment.Id,
                    shipment.TenantId,
                    shipment.LegalEntityId,
                    shipment.DeliveryRequestId,
                    delivery.SalesOrderId,
                    shipment.ShipmentNumber,
                    shipment.Status,
                    shipment.Carrier,
                    shipment.TrackingNumber,
                    shipment.ShippedAt,
                    shipment.EstimatedDeliveryAt,
                    shipment.DeliveredAt,
                    proof == null ? null : proof.RecipientName,
                    proof == null ? null : proof.ReceivedAt))
            .ToListAsync(cancellationToken);

        return rows;
    }
}
