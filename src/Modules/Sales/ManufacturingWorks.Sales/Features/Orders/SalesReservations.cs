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
            new DocumentReference("Sales", "sales_order", order.Id)
            {
                DocumentNumber = order.DocumentNumber,
                Version = order.Version,
            },
            cancellationToken);
        var activeById = active.ToDictionary(x => x.ReservationId);
        var lineIds = lines.Select(x => x.Id).ToList();
        List<SalesOrderLineReservation> rows = lineIds.Count == 0
            ? new List<SalesOrderLineReservation>()
            : await database.SalesOrderLineReservations
                .Where(x => x.TenantId == tenantId && lineIds.Contains(x.SalesOrderLineId))
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);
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
                CreatedAt = DateTimeOffset.UtcNow,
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
                SerialId = serialId,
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
