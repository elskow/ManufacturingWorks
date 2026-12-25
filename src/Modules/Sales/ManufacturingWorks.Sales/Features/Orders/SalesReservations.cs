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
            false,
            cancellationToken);
        return ReconcileCore(database, lines, rows, activeById);
    }

    internal static Task<IReadOnlyDictionary<Guid, SalesReservationProjection>> ReconcileBatchAsync(
        SalesDbContext database,
        IStockReservations reservations,
        Guid tenantId,
        IReadOnlyList<SalesOrder> orders,
        IReadOnlyDictionary<Guid, List<SalesOrderLine>> linesByOrder,
        CancellationToken cancellationToken)
    {
        return BatchAsync(
            database,
            reservations,
            tenantId,
            orders,
            linesByOrder,
            false,
            cancellationToken);
    }

    internal static Task<IReadOnlyDictionary<Guid, SalesReservationProjection>> ProjectBatchReadOnlyAsync(
        SalesDbContext database,
        IStockReservations reservations,
        Guid tenantId,
        IReadOnlyList<SalesOrder> orders,
        IReadOnlyDictionary<Guid, List<SalesOrderLine>> linesByOrder,
        CancellationToken cancellationToken)
    {
        return BatchAsync(
            database,
            reservations,
            tenantId,
            orders,
            linesByOrder,
            true,
            cancellationToken);
    }

    private static async Task<IReadOnlyDictionary<Guid, SalesReservationProjection>> BatchAsync(
        SalesDbContext database,
        IStockReservations reservations,
        Guid tenantId,
        IReadOnlyList<SalesOrder> orders,
        IReadOnlyDictionary<Guid, List<SalesOrderLine>> linesByOrder,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        if (orders.Count == 0) return new Dictionary<Guid, SalesReservationProjection>();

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
        var rows = await LoadRowsAsync(
            database,
            tenantId,
            lineIds,
            readOnly,
            cancellationToken);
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
            projections[order.Id] = readOnly
                ? ProjectCoreReadOnly(lines, orderRows, activeById)
                : ReconcileCore(database, lines, orderRows, activeById);
        }

        return projections;
    }

    private static DocumentReference Demand(SalesOrder order)
    {
        return new DocumentReference("Sales", "sales_order", order.Id)
        {
            DocumentNumber = order.DocumentNumber,
            Version = order.Version
        };
    }

    private static Task<List<SalesOrderLineReservation>> LoadRowsAsync(
        SalesDbContext database,
        Guid tenantId,
        List<Guid> lineIds,
        bool asNoTracking,
        CancellationToken cancellationToken)
    {
        if (lineIds.Count == 0)
            return Task.FromResult(new List<SalesOrderLineReservation>());

        var query = database.SalesOrderLineReservations
            .Where(x => x.TenantId == tenantId && lineIds.Contains(x.SalesOrderLineId));

        if (asNoTracking) query = query.AsNoTracking();

        return query
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    private static SalesReservationProjection ProjectCoreReadOnly(
        IReadOnlyList<SalesOrderLine> lines,
        IReadOnlyList<SalesOrderLineReservation> rows,
        IReadOnlyDictionary<Guid, ReservationDetail> activeById)
    {
        var plan = PlanRows(lines, rows, activeById);
        var (projectedLines, _) = ProjectLines(lines, plan.Rows, activeById);
        return new SalesReservationProjection(projectedLines, plan.Rows, activeById, false);
    }

    private static SalesReservationProjection ReconcileCore(
        SalesDbContext database,
        IReadOnlyList<SalesOrderLine> lines,
        List<SalesOrderLineReservation> rows,
        IReadOnlyDictionary<Guid, ReservationDetail> activeById)
    {
        var plan = PlanRows(lines, rows, activeById);

        foreach (var row in plan.Added)
            database.SalesOrderLineReservations.Add(row);

        foreach (var row in plan.Removed)
            database.SalesOrderLineReservations.Remove(row);

        foreach (var (previous, current) in plan.Updated)
            database.Entry(previous).CurrentValues.SetValues(current);

        rows.Clear();
        rows.AddRange(plan.Rows);

        var (projectedLines, changedLines) = ProjectLines(lines, plan.Rows, activeById);

        foreach (var line in changedLines)
            UpdateLine(database, line);

        return new SalesReservationProjection(
            projectedLines,
            rows,
            activeById,
            plan.Changed || changedLines.Count > 0);
    }

    private static SalesReservationPlan PlanRows(
        IReadOnlyList<SalesOrderLine> lines,
        IReadOnlyList<SalesOrderLineReservation> rows,
        IReadOnlyDictionary<Guid, ReservationDetail> activeById)
    {
        var working = rows.ToList();
        var added = new List<SalesOrderLineReservation>();
        var removed = new List<SalesOrderLineReservation>();
        var updated = new List<(SalesOrderLineReservation Previous, SalesOrderLineReservation Current)>();

        foreach (var line in lines)
        {
            if (line.ReservationId is not { } legacyReservationId
                || !activeById.ContainsKey(legacyReservationId)
                || working.Any(x => x.SalesOrderLineId == line.Id && x.ReservationId == legacyReservationId))
                continue;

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

            added.Add(legacyRow);
            working.Add(legacyRow);
        }

        for (var index = working.Count - 1; index >= 0; index--)
        {
            var row = working[index];

            if (activeById.ContainsKey(row.ReservationId)) continue;

            removed.Add(row);
            working.RemoveAt(index);
        }

        for (var index = 0; index < working.Count; index++)
        {
            var row = working[index];
            var quantity = Amounts.RoundQuantity(activeById[row.ReservationId].RemainingQuantity);

            if (row.Quantity == quantity) continue;

            var updatedRow = row with { Quantity = quantity };
            updated.Add((row, updatedRow));
            working[index] = updatedRow;
        }

        return new SalesReservationPlan(
            working,
            added,
            removed,
            updated,
            added.Count > 0 || removed.Count > 0 || updated.Count > 0);
    }

    private static (List<SalesOrderLine> Lines, List<SalesOrderLine> Changed) ProjectLines(
        IReadOnlyList<SalesOrderLine> lines,
        IReadOnlyList<SalesOrderLineReservation> rows,
        IReadOnlyDictionary<Guid, ReservationDetail> activeById)
    {
        var rowsByLine = rows
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList());
        var projectedLines = new List<SalesOrderLine>(lines.Count);
        var changedLines = new List<SalesOrderLine>();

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
                foreach (var row in lineRows)
                {
                    var activeReservation = activeById[row.ReservationId];
                    lotId ??= row.LotId ?? activeReservation.LotId;
                    serialId ??= row.SerialId ?? activeReservation.SerialId;
                }

            if (line.ReservedQuantity == reservedQuantity
                && line.BackorderQuantity == backorderQuantity
                && line.ReservationId == reservationId
                && line.LotId == lotId
                && line.SerialId == serialId)
            {
                projectedLines.Add(line);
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

            changedLines.Add(updatedLine);
            projectedLines.Add(updatedLine);
        }

        return (projectedLines, changedLines);
    }

    private sealed record SalesReservationPlan(
        List<SalesOrderLineReservation> Rows,
        List<SalesOrderLineReservation> Added,
        List<SalesOrderLineReservation> Removed,
        List<(SalesOrderLineReservation Previous, SalesOrderLineReservation Current)> Updated,
        bool Changed);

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