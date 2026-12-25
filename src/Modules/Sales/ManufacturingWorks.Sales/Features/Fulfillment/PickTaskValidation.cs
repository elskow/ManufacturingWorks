using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal sealed record PickReservationNeed(
    Guid DeliveryRequestLineId,
    Guid OrderLineId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    decimal Quantity,
    string Field);

internal static class PickTaskValidation
{
    internal static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<ReservationDetail>>> ReservationsByDeliveryLineAsync(
        SalesDbContext database,
        IStockReservations reservations,
        Guid tenantId,
        DeliveryRequest delivery,
        IReadOnlyList<DeliveryRequestLine> deliveryLines,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, IReadOnlyList<ReservationDetail>>();
        var active = await reservations.GetActiveByDemand(
            tenantId,
            new DocumentReference("Sales", "sales_order", delivery.SalesOrderId),
            cancellationToken);
        var activeById = active
            .Where(x => x.StockStatus == StockStatuses.Available && x.RemainingQuantity > 0)
            .ToDictionary(x => x.ReservationId);
        var orderLineIds = deliveryLines.Select(x => x.SalesOrderLineId).Distinct().ToList();
        var rows = orderLineIds.Count == 0
            ? []
            : await database.SalesOrderLineReservations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && orderLineIds.Contains(x.SalesOrderLineId))
                .ToListAsync(cancellationToken);

        foreach (var deliveryLine in deliveryLines)
        {
            result[deliveryLine.Id] = rows
                .Where(row => row.SalesOrderLineId == deliveryLine.SalesOrderLineId)
                .Select(row => activeById.GetValueOrDefault(row.ReservationId))
                .Where(reservation => reservation is not null)
                .Select(reservation => reservation!)
                .ToList();
        }

        return result;
    }

    internal static void EnsureReservationCoverage(
        IReadOnlyDictionary<Guid, IReadOnlyList<ReservationDetail>> reservationsByDeliveryLine,
        IReadOnlyCollection<PickReservationNeed> needs)
    {
        foreach (var group in needs.GroupBy(x => new
        {
            x.OrderLineId,
            x.ItemId,
            x.WarehouseId,
            x.StorageLocationId,
            x.LotId,
            x.SerialId
        }))
        {
            var required = Amounts.RoundQuantity(group.Sum(x => x.Quantity));

            if (required <= 0)
            {
                continue;
            }

            var candidates = group
                .SelectMany(x => reservationsByDeliveryLine.GetValueOrDefault(x.DeliveryRequestLineId) ?? [])
                .Where(x => x.ItemId == group.Key.ItemId
                    && x.WarehouseId == group.Key.WarehouseId
                    && x.StorageLocationId == group.Key.StorageLocationId
                    && x.LotId == group.Key.LotId
                    && x.SerialId == group.Key.SerialId)
                .DistinctBy(x => x.ReservationId)
                .ToList();
            var reserved = Amounts.RoundQuantity(candidates.Sum(x => x.RemainingQuantity));

            if (reserved + 0.000000m >= required)
            {
                continue;
            }

            var field = group.First().Field;
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_EXCEEDS_RESERVATION,
                "The picked quantity exceeds the remaining stock reservation for the line, location, and tracking identity.",
                new Dictionary<string, string>
                {
                    [$"{field}.quantity.value"] = reserved.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["salesOrderLineId"] = group.Key.OrderLineId.ToString()
                });
        }
    }

    internal static async Task EnsureLocationsAsync(
        IWarehouseDirectory warehouses,
        PickTask task,
        IReadOnlyList<PickTaskLine> lines,
        IReadOnlyDictionary<Guid, string> fieldsByLine,
        CancellationToken cancellationToken)
    {
        var resolved = new Dictionary<Guid, bool>();

        foreach (var line in lines)
        {
            var field = fieldsByLine[line.Id];

            if (line.StorageLocationId is not { } locationId || locationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.SALES_LOCATION_INVALID,
                    "A storage location is required to pick a line.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = "Required." });
            }

            if (!resolved.TryGetValue(locationId, out var valid))
            {
                var snapshot = await warehouses.Resolve(task.WarehouseId, locationId, cancellationToken);
                valid = snapshot is not null
                    && snapshot.TenantId == task.TenantId
                    && snapshot.LegalEntityId == task.LegalEntityId
                    && snapshot.WarehouseId == task.WarehouseId
                    && snapshot.IsWarehouseActive
                    && snapshot.RequestedLocation is { IsActive: true };
                resolved[locationId] = valid;
            }

            if (!valid)
            {
                throw new Rejection(
                    RejectionCodes.SALES_LOCATION_INVALID,
                    "The storage location is not active in the delivery warehouse of this legal entity.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = locationId.ToString() });
            }
        }
    }

    internal static async Task EnsureStockAvailabilityAsync(
        IStockAvailabilityReader availability,
        PickTask task,
        IReadOnlyList<PickTaskLine> lines,
        CancellationToken cancellationToken)
    {
        var groups = lines
            .Where(line => line.PickedQuantity > 0)
            .GroupBy(line => new
            {
                line.ItemId,
                line.StorageLocationId,
                line.LotId,
                line.SerialId
            });

        foreach (var group in groups)
        {
            if (group.Key.StorageLocationId is not { } locationId || locationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.SALES_LOCATION_INVALID,
                    "A storage location is required to pick a line.",
                    new Dictionary<string, string> { ["storageLocationId"] = "Required." });
            }

            var rows = await availability.Get(
                new StockAvailabilityQuery(
                    task.LegalEntityId,
                    group.Key.ItemId,
                    task.WarehouseId,
                    locationId,
                    group.Key.LotId,
                    group.Key.SerialId,
                    "owned",
                    null,
                    StockStatuses.Available),
                cancellationToken);
            var onHand = Amounts.RoundQuantity(rows.Sum(row => row.OnHand));
            var required = Amounts.RoundQuantity(group.Sum(line => line.PickedQuantity));

            if (onHand + 0.000000m >= required)
            {
                continue;
            }

            throw new Rejection(
                RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE,
                "Available stock at the picking location does not cover the picked quantity.",
                new Dictionary<string, string>
                {
                    ["lines"] = group.First().Id.ToString(),
                    ["onHand"] = onHand.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["required"] = required.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }
    }
}
