using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal sealed record SalesReservationProjection(
    IReadOnlyList<SalesOrderLine> Lines,
    IReadOnlyList<SalesOrderLineReservation> Rows,
    IReadOnlyDictionary<Guid, ReservationDetail> Active,
    bool Changed);

internal static class SalesReservations
{
    internal static async Task<SalesReservationProjection> ReconcileAsync(
        SalesDbContext database,
        IStockReservations reservations,
        Guid tenantId,
        SalesOrder order,
        IReadOnlyList<SalesOrderLine> lines,
        CancellationToken cancellationToken)
    {
        var active = await reservations.GetActiveByDemand(
            tenantId,
            Demand(order),
            cancellationToken);
        var activeById = active.ToDictionary(x => x.ReservationId);
        var rows = await LoadRowsAsync(
            database,
            tenantId,
            lines.Select(x => x.Id).ToList(),
            cancellationToken);
        return ReconcileCore(database, lines, rows, activeById);
    }

    internal static async Task<IReadOnlyDictionary<Guid, SalesReservationProjection>> ReconcileBatchAsync(
        SalesDbContext database,
        IStockReservations reservations,
        Guid tenantId,
        IReadOnlyList<SalesOrder> orders,
        IReadOnlyDictionary<Guid, List<SalesOrderLine>> linesByOrder,
        CancellationToken cancellationToken)
    {
        if (orders.Count == 0)
        {
            return new Dictionary<Guid, SalesReservationProjection>();
        }

        var active = await reservations.GetActiveByDemands(
            tenantId,
            orders.Select(Demand).ToList(),
            cancellationToken);
        var activeByDemand = active
            .GroupBy(x => (x.Demand.Module, x.Demand.DocumentType, x.Demand.DocumentId))
            .ToDictionary(
                group => group.Key,
                group => group.ToDictionary(x => x.ReservationId));
        var linesByOrderId = orders.ToDictionary(
            order => order.Id,
            order => linesByOrder.GetValueOrDefault(order.Id, []));
        var lineIds = linesByOrderId.Values
            .SelectMany(lines => lines)
            .Select(line => line.Id)
            .ToList();
        var rows = await LoadRowsAsync(database, tenantId, lineIds, cancellationToken);
        var orderIdByLineId = linesByOrderId.Values
            .SelectMany(lines => lines)
            .ToDictionary(line => line.Id, line => line.SalesOrderId);
        var rowsByOrderId = rows
            .GroupBy(row => orderIdByLineId[row.SalesOrderLineId])
            .ToDictionary(group => group.Key, group => group.ToList());
        var projections = new Dictionary<Guid, SalesReservationProjection>(orders.Count);

        foreach (var order in orders)
        {
            var lines = linesByOrderId[order.Id];
            var demand = Demand(order);
            var activeById = activeByDemand.GetValueOrDefault(
                    (demand.Module, demand.DocumentType, demand.DocumentId))
                ?? new Dictionary<Guid, ReservationDetail>();
            var orderRows = rowsByOrderId.GetValueOrDefault(order.Id, []);
            projections[order.Id] = ReconcileCore(database, lines, orderRows, activeById);
        }

        return projections;
    }

    private static DocumentReference Demand(SalesOrder order) =>
        new("Sales", "sales_order", order.Id)
        {
            DocumentNumber = order.DocumentNumber,
            Version = order.Version
        };

    private static Task<List<SalesOrderLineReservation>> LoadRowsAsync(
        SalesDbContext database,
        Guid tenantId,
        List<Guid> lineIds,
        CancellationToken cancellationToken) =>
        lineIds.Count == 0
            ? Task.FromResult(new List<SalesOrderLineReservation>())
            : database.SalesOrderLineReservations
                .Where(x => x.TenantId == tenantId && lineIds.Contains(x.SalesOrderLineId))
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

    private static SalesReservationProjection ReconcileCore(
        SalesDbContext database,
        IReadOnlyList<SalesOrderLine> lines,
        List<SalesOrderLineReservation> rows,
        IReadOnlyDictionary<Guid, ReservationDetail> activeById)
    {
        var changed = false;

        foreach (var line in lines)
        {
            if (line.ReservationId is not { } legacyReservationId
                || !activeById.ContainsKey(legacyReservationId)
                || rows.Any(x => x.SalesOrderLineId == line.Id && x.ReservationId == legacyReservationId))
            {
                continue;
            }

            var legacyRow = new SalesOrderLineReservation
            {
                Id = Guid.NewGuid(),
                TenantId = line.TenantId,
                SalesOrderLineId = line.Id,
                ReservationId = legacyReservationId,
                Quantity = Amounts.RoundQuantity(activeById[legacyReservationId].RemainingQuantity),
                LotId = activeById[legacyReservationId].LotId,
                SerialId = activeById[legacyReservationId].SerialId,
                CreatedAt = DateTimeOffset.UtcNow
            };

            database.SalesOrderLineReservations.Add(legacyRow);
            rows.Add(legacyRow);
            changed = true;
        }

        for (var index = rows.Count - 1; index >= 0; index--)
        {
            var row = rows[index];

            if (!activeById.ContainsKey(row.ReservationId))
            {
                database.SalesOrderLineReservations.Remove(row);
                rows.RemoveAt(index);
                changed = true;
            }
        }

        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var quantity = Amounts.RoundQuantity(activeById[row.ReservationId].RemainingQuantity);

            if (row.Quantity != quantity)
            {
                var updatedRow = row with { Quantity = quantity };
                database.Entry(row).CurrentValues.SetValues(updatedRow);
                rows[index] = updatedRow;
                changed = true;
            }
        }

        var rowsByLine = rows
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList());
        var updatedLines = new List<SalesOrderLine>(lines.Count);

        foreach (var line in lines)
        {
            var lineRows = rowsByLine.GetValueOrDefault(line.Id, []);
            var reservedQuantity = Amounts.RoundQuantity(
                lineRows.Sum(row => activeById[row.ReservationId].RemainingQuantity));
            var backorderQuantity = Math.Max(
                0,
                Amounts.RoundQuantity(
                    line.OrderedQuantity - reservedQuantity - line.DeliveredQuantity - line.CancelledQuantity));
            Guid? reservationId = lineRows.Count == 0 ? null : lineRows[0].ReservationId;
            var lotId = line.LotId;
            var serialId = line.SerialId;

            if (line.LotId is null || line.SerialId is null)
            {
                foreach (var row in lineRows)
                {
                    var activeReservation = activeById[row.ReservationId];
                    lotId ??= row.LotId ?? activeReservation.LotId;
                    serialId ??= row.SerialId ?? activeReservation.SerialId;
                }
            }

            if (line.ReservedQuantity == reservedQuantity
                && line.BackorderQuantity == backorderQuantity
                && line.ReservationId == reservationId
                && line.LotId == lotId
                && line.SerialId == serialId)
            {
                updatedLines.Add(line);
                continue;
            }

            var updatedLine = line with
            {
                ReservedQuantity = reservedQuantity,
                BackorderQuantity = backorderQuantity,
                ReservationId = reservationId,
                LotId = lotId,
                SerialId = serialId
            };

            UpdateLine(database, updatedLine);
            updatedLines.Add(updatedLine);
            changed = true;
        }

        return new SalesReservationProjection(updatedLines, rows, activeById, changed);
    }

    internal static void UpdateLine(SalesDbContext database, SalesOrderLine updated)
    {
        var tracked = database.SalesOrderLines.Local.FirstOrDefault(x => x.Id == updated.Id);

        if (tracked is not null)
        {
            database.Entry(tracked).CurrentValues.SetValues(updated);
            return;
        }

        database.SalesOrderLines.Update(updated);
    }
}
