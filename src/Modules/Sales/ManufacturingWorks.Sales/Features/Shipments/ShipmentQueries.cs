using ManufacturingWorks.Contracts;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class ShipmentQueries
{
    internal static Task<Shipment?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid shipmentId,
        CancellationToken cancellationToken) =>
        database.Shipments
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == shipmentId,
                cancellationToken);

    internal static async Task<Shipment> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid shipmentId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.shipments
            WHERE tenant_id = {tenantId} AND id = {shipmentId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Shipments
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == shipmentId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No shipment matches the identifier.");
    }

    internal static async Task<Shipment?> LockActiveForDeliveryAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.shipments
            WHERE tenant_id = {tenantId}
                AND delivery_request_id = {deliveryRequestId}
                AND status <> 'cancelled'
            ORDER BY created_at DESC, id DESC
            LIMIT 1
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Shipments
            .Where(x => x.TenantId == tenantId
                && x.DeliveryRequestId == deliveryRequestId
                && x.Status != ShipmentStatuses.Cancelled)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    internal static async Task<List<Shipment>> LockForDeliveryAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.shipments
            WHERE tenant_id = {tenantId} AND delivery_request_id = {deliveryRequestId}
            ORDER BY created_at, id
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Shipments
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    internal static async Task<ShipmentView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Shipment shipment,
        bool includeEvents,
        CancellationToken cancellationToken) =>
        (await ViewsAsync(database, tenantId, [shipment], includeEvents, cancellationToken))[0];

    internal static async Task<List<ShipmentView>> ViewsAsync(
        SalesDbContext database,
        Guid tenantId,
        IReadOnlyList<Shipment> shipments,
        bool includeEvents,
        CancellationToken cancellationToken)
    {
        if (shipments.Count == 0)
        {
            return [];
        }

        var shipmentIds = shipments.Select(x => x.Id).Distinct().ToList();
        var deliveryIds = shipments.Select(x => x.DeliveryRequestId).Distinct().ToList();
        var deliveries = await database.DeliveryRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && deliveryIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var orderIds = deliveries.Values.Select(x => x.SalesOrderId).Distinct().ToList();
        var orderNumbers = orderIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await database.SalesOrders
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && orderIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.DocumentNumber, cancellationToken);
        var packages = await database.ShipmentPackages
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && shipmentIds.Contains(x.ShipmentId))
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var packagesByShipment = packages
            .GroupBy(x => x.ShipmentId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var proofs = await database.ProofsOfDelivery
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && shipmentIds.Contains(x.ShipmentId))
            .ToDictionaryAsync(x => x.ShipmentId, cancellationToken);
        var events = includeEvents
            ? await database.ShipmentEvents
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && shipmentIds.Contains(x.ShipmentId))
                .OrderBy(x => x.OccurredAt)
                .ThenBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken)
            : [];
        var eventsByShipment = events
            .GroupBy(x => x.ShipmentId)
            .ToDictionary(group => group.Key, group => group.ToList());

        return shipments
            .Select(shipment =>
            {
                var hasDelivery = deliveries.TryGetValue(shipment.DeliveryRequestId, out var delivery);
                var orderNumber = hasDelivery && orderNumbers.TryGetValue(delivery!.SalesOrderId, out var number)
                    ? number
                    : "";
                var proof = proofs.GetValueOrDefault(shipment.Id);
                var packageViews = packagesByShipment
                    .GetValueOrDefault(shipment.Id, [])
                    .Select(package => new ShipmentPackageView(
                        package.Id,
                        package.PackRecordId,
                        package.PackageNumber,
                        package.PackageType,
                        Format.Quantity(package.Quantity, "pkg"),
                        package.GrossWeight,
                        package.Dimensions))
                    .ToList();
                var eventViews = eventsByShipment
                    .GetValueOrDefault(shipment.Id, [])
                    .Select(shipmentEvent => new ShipmentEventView(
                        shipmentEvent.Id,
                        shipmentEvent.OccurredAt,
                        shipmentEvent.Status,
                        shipmentEvent.Location,
                        shipmentEvent.Description,
                        shipmentEvent.RecordedBy,
                        shipmentEvent.ShipmentVersion,
                        shipmentEvent.CreatedAt))
                    .ToList();
                var proofView = proof is null
                    ? null
                    : new ProofOfDeliveryView(
                        proof.Id,
                        proof.ShipmentId,
                        proof.RecipientName,
                        proof.ReceivedAt,
                        proof.SignatureText,
                        proof.Note,
                        proof.PhotoReference,
                        proof.DocumentReference,
                        proof.RecordedBy,
                        proof.Version,
                        proof.CreatedAt,
                        proof.UpdatedAt);

                return new ShipmentView(
                    shipment.Id,
                    shipment.ShipmentNumber,
                    shipment.DeliveryRequestId,
                    hasDelivery ? delivery!.DocumentNumber : "",
                    hasDelivery ? delivery!.SalesOrderId : Guid.Empty,
                    orderNumber,
                    shipment.LegalEntityId,
                    shipment.WarehouseId,
                    shipment.Status,
                    shipment.Carrier,
                    shipment.TrackingNumber,
                    shipment.ShippedAt,
                    shipment.EstimatedDeliveryAt,
                    shipment.DeliveredAt,
                    shipment.CreatedBy,
                    shipment.CreatedAt,
                    shipment.UpdatedAt,
                    shipment.Version,
                    packageViews,
                    eventViews,
                    proofView);
            })
            .ToList();
    }

    internal static ShipmentSummaryView Summary(Shipment shipment, ProofOfDelivery? proof) =>
        new(
            shipment.Id,
            shipment.ShipmentNumber,
            shipment.Status,
            shipment.Carrier,
            shipment.TrackingNumber,
            shipment.ShippedAt,
            shipment.EstimatedDeliveryAt,
            shipment.DeliveredAt,
            proof?.RecipientName,
            proof?.ReceivedAt,
            shipment.Version);
}
