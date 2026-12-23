using ManufacturingWorks.Contracts;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class DeliveryFulfillmentQueries
{
    internal static async Task<Dictionary<Guid, DeliveryFulfillmentProgress>> ProgressAsync(
        SalesDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> deliveryRequestIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, DeliveryFulfillmentProgress>();
        var ids = deliveryRequestIds.Where(id => id != Guid.Empty).Distinct().ToList();

        if (ids.Count == 0)
        {
            return result;
        }

        var tasks = await database.PickTasks
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.DeliveryRequestId))
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var taskByDelivery = tasks
            .GroupBy(x => x.DeliveryRequestId)
            .ToDictionary(
                group => group.Key,
                group => group.LastOrDefault(x => x.Status != PickTaskStatuses.Cancelled) ?? group.Last());

        var taskIds = taskByDelivery.Values.Select(x => x.Id).ToList();
        var taskLines = taskIds.Count == 0
            ? []
            : await database.PickTaskLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && taskIds.Contains(x.PickTaskId))
                .ToListAsync(cancellationToken);

        var pickedByDelivery = taskByDelivery.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyDictionary<Guid, decimal>)taskLines
                .Where(line => line.PickTaskId == pair.Value.Id)
                .GroupBy(line => line.DeliveryRequestLineId)
                .ToDictionary(group => group.Key, group => group.Sum(line => line.PickedQuantity)));

        var packedRows = await (
                from line in database.PackRecordLines.AsNoTracking()
                join pack in database.PackRecords.AsNoTracking() on line.PackRecordId equals pack.Id
                where line.TenantId == tenantId && ids.Contains(pack.DeliveryRequestId)
                select new { pack.DeliveryRequestId, line.DeliveryRequestLineId, line.Quantity })
            .ToListAsync(cancellationToken);

        var packedByDelivery = packedRows
            .GroupBy(row => row.DeliveryRequestId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyDictionary<Guid, decimal>)group
                    .GroupBy(row => row.DeliveryRequestLineId)
                    .ToDictionary(lines => lines.Key, lines => lines.Sum(row => row.Quantity)));

        var deliveryLines = await database.DeliveryRequestLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.DeliveryRequestId))
            .ToListAsync(cancellationToken);
        var shipments = await database.Shipments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.DeliveryRequestId))
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var shipmentByDelivery = shipments
            .GroupBy(x => x.DeliveryRequestId)
            .ToDictionary(
                group => group.Key,
                group => group.LastOrDefault(x => x.Status != ShipmentStatuses.Cancelled) ?? group.Last());
        var shipmentIds = shipmentByDelivery.Values.Select(x => x.Id).ToList();
        var proofs = shipmentIds.Count == 0
            ? []
            : await database.ProofsOfDelivery
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && shipmentIds.Contains(x.ShipmentId))
                .ToListAsync(cancellationToken);
        var proofByShipment = proofs.ToDictionary(x => x.ShipmentId);

        foreach (var deliveryRequestId in ids)
        {
            var task = taskByDelivery.GetValueOrDefault(deliveryRequestId);
            var picked = pickedByDelivery.GetValueOrDefault(deliveryRequestId)
                ?? new Dictionary<Guid, decimal>();
            var packed = packedByDelivery.GetValueOrDefault(deliveryRequestId)
                ?? new Dictionary<Guid, decimal>();
            var lines = deliveryLines.Where(x => x.DeliveryRequestId == deliveryRequestId).ToList();
            var packingComplete = lines.Count > 0
                && lines.All(line => line.RequestedQuantity > 0
                    && Amounts.RoundQuantity(packed.GetValueOrDefault(line.Id)) >= Amounts.RoundQuantity(line.RequestedQuantity));
            var shipment = shipmentByDelivery.GetValueOrDefault(deliveryRequestId);

            result[deliveryRequestId] = new DeliveryFulfillmentProgress(
                task,
                picked,
                packed,
                packingComplete,
                shipment,
                shipment is null ? null : proofByShipment.GetValueOrDefault(shipment.Id));
        }

        return result;
    }

    internal static async Task<DeliveryPackingView> PackingViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        var delivery = await DeliveryRequestQueries.FindAsync(database, tenantId, deliveryRequestId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No delivery request matches the identifier.");

        var deliveryLines = await DeliveryRequestQueries.LinesAsync(database, tenantId, deliveryRequestId, cancellationToken);
        var packages = await database.PackRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.PackedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var packageIds = packages.Select(x => x.Id).ToList();
        var packageLines = packageIds.Count == 0
            ? []
            : await database.PackRecordLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && packageIds.Contains(x.PackRecordId))
                .OrderBy(x => x.Id)
                .ToListAsync(cancellationToken);
        var progress = await ProgressAsync(database, tenantId, [deliveryRequestId], cancellationToken);
        var packed = progress.GetValueOrDefault(deliveryRequestId)?.PackedQuantities
            ?? new Dictionary<Guid, decimal>();

        var packageViews = packages
            .Select(pack => new PackRecordView(
                pack.Id,
                pack.PackageNumber,
                pack.PackageType,
                Format.Quantity(pack.Quantity, "pkg"),
                pack.GrossWeight,
                pack.Dimensions,
                pack.PackedBy,
                pack.PackedAt,
                packageLines
                    .Where(line => line.PackRecordId == pack.Id)
                    .Select(line => new PackRecordLineView(
                        line.Id,
                        line.DeliveryRequestLineId,
                        line.ItemId,
                        line.LotId,
                        line.SerialId,
                        Format.Quantity(line.Quantity, line.Uom)))
                    .ToList(),
                pack.Version))
            .ToList();

        var lineViews = deliveryLines
            .OrderBy(x => x.LineNumber)
            .Select(line =>
            {
                var packedQuantity = packed.GetValueOrDefault(line.Id);
                return new DeliveryPackingLineView(
                    line.Id,
                    line.LineNumber,
                    line.ItemId,
                    Format.Quantity(line.RequestedQuantity, line.Uom),
                    Format.Quantity(packedQuantity, line.Uom),
                    Format.Quantity(Math.Max(0m, line.RequestedQuantity - packedQuantity), line.Uom));
            })
            .ToList();

        var packingComplete = progress.GetValueOrDefault(deliveryRequestId)?.PackingComplete ?? false;
        return new DeliveryPackingView(delivery.Id, packageViews, lineViews, packingComplete, delivery.Version);
    }
}
