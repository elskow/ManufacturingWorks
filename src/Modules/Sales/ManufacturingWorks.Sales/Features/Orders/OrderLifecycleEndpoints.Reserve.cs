using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Sales;

internal static partial class OrderLifecycleEndpoints
{
    internal static async Task<IResult> Reserve(
        Guid salesOrderId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IStockReservations reservations,
        IStockAvailabilityReader availability,
        IInventorySettingsReader inventorySettings,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<ReserveSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status is not (SalesOrderStatuses.Confirmed
            or SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved
            or SalesOrderStatuses.PartiallyDelivered
            or SalesOrderStatuses.PartiallyInvoiced))
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                $"A sales order in {order.Status} cannot reserve stock.",
                "status",
                order.Status);
        }

        var trackedLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);
        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            trackedLines,
            cancellationToken);
        var lines = projection.Lines.ToList();
        var linesById = lines.ToDictionary(x => x.Id);
        var reservationRows = projection.Rows.ToList();
        var requested = (body?.Lines ?? [])
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(x => x.Key, x => x.Last());

        var converter = uomConverter;
        var expiryDays = (await inventorySettings.Get(tenantId, order.LegalEntityId, cancellationToken)).ReservationExpiryDays;
        var changed = projection.Changed;
        var candidates = new List<(SalesOrderLine Line, Guid StorageLocationId, Guid? LotId, Guid? SerialId, decimal Quantity)>();

        foreach (var line in lines)
        {
            var fulfilled = Math.Max(line.DeliveredQuantity, line.InvoicedQuantity);
            var remaining = Amounts.RoundQuantity(
                line.OrderedQuantity - line.ReservedQuantity - fulfilled - line.CancelledQuantity);

            if (remaining <= 0)
            {
                continue;
            }

            requested.TryGetValue(line.Id, out var overrideLine);
            var storageLocationId = overrideLine?.StorageLocationId ?? line.StorageLocationId;
            var lotId = overrideLine?.LotId ?? line.LotId;
            var serialId = overrideLine?.SerialId ?? line.SerialId;

            if (storageLocationId is null || storageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.SALES_STORAGE_LOCATION_REQUIRED,
                    "A storage location is required before stock can be reserved.",
                    "salesOrderLineId",
                    line.Id.ToString());
            }

            candidates.Add((line, storageLocationId.Value, lotId, serialId, remaining));
        }

        var candidateItemIds = candidates.Select(x => x.Line.ItemId).Distinct().ToArray();
        var itemSnapshots = new Dictionary<Guid, ItemSnapshot>();
        var availabilityByKey = new Dictionary<(Guid ItemId, Guid WarehouseId, Guid StorageLocationId, Guid? LotId, Guid? SerialId), List<StockAvailability>>();

        if (candidateItemIds.Length > 0)
        {
            foreach (var item in await items.GetMany(tenantId, candidateItemIds, cancellationToken))
            {
                itemSnapshots[item.ItemId] = item;
            }
        }

        var reservationLines = new List<SalesOrderLine>(candidates.Count);
        var reservationRequests = new List<ReservationRequest>(candidates.Count);
        var allocatedByKey = new Dictionary<(Guid ItemId, Guid WarehouseId, Guid StorageLocationId, Guid? LotId, Guid? SerialId, string Uom), decimal>();

        foreach (var candidate in candidates)
        {
            if (!itemSnapshots.TryGetValue(candidate.Line.ItemId, out var item))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No item matches the identifier.");
            }

            SalesItems.EnsureTracking(
                item,
                candidate.Line.OrderedQuantity,
                candidate.LotId,
                candidate.SerialId,
                $"lines[{candidate.Line.LineNumber - 1}]");

            decimal quantity;

            if (item.Tracking.SerialTracked)
            {
                quantity = candidate.Quantity;
            }
            else
            {
                var availabilityKey = (
                    candidate.Line.ItemId,
                    candidate.Line.WarehouseId,
                    candidate.StorageLocationId,
                    candidate.LotId,
                    candidate.SerialId);

                if (!availabilityByKey.TryGetValue(availabilityKey, out var rows))
                {
                    rows = (await availability.Get(
                        new StockAvailabilityQuery(
                            order.LegalEntityId,
                            candidate.Line.ItemId,
                            candidate.Line.WarehouseId,
                            candidate.StorageLocationId,
                            candidate.LotId,
                            candidate.SerialId,
                            Ownership: "owned"),
                        cancellationToken)).ToList();
                    availabilityByKey[availabilityKey] = rows;
                }

                var available = Amounts.RoundQuantity(rows.Sum(x => x.Available));

                if (!string.Equals(item.BaseUom, candidate.Line.Uom, StringComparison.OrdinalIgnoreCase))
                {
                    available = converter is null
                        ? candidate.Quantity
                        : Amounts.RoundQuantity(
                            await converter.Convert(tenantId, available, item.BaseUom, candidate.Line.Uom, item.ItemId, cancellationToken));
                }

                var allocationKey = (
                    candidate.Line.ItemId,
                    candidate.Line.WarehouseId,
                    candidate.StorageLocationId,
                    candidate.LotId,
                    candidate.SerialId,
                    candidate.Line.Uom);
                var alreadyAllocated = allocatedByKey.GetValueOrDefault(allocationKey);
                available = Math.Max(0, Amounts.RoundQuantity(available - alreadyAllocated));
                quantity = Math.Min(candidate.Quantity, available);

                if (quantity > 0)
                {
                    allocatedByKey[allocationKey] = Amounts.RoundQuantity(alreadyAllocated + quantity);
                }
            }

            if (quantity <= 0)
            {
                continue;
            }

            var attemptNumber = reservationRows.Count(x => x.SalesOrderLineId == candidate.Line.Id);

            reservationLines.Add(candidate.Line);
            reservationRequests.Add(new ReservationRequest(
                $"sales-reserve:{order.Id}:{candidate.Line.Id}:{order.Version}:{attemptNumber}",
                order.LegalEntityId,
                candidate.Line.ItemId,
                candidate.Line.WarehouseId,
                candidate.StorageLocationId,
                quantity,
                candidate.Line.Uom,
                new DocumentReference("Sales", "sales_order", order.Id)
                {
                    DocumentNumber = order.DocumentNumber,
                    Version = order.Version
                },
                now.AddDays(expiryDays),
                candidate.LotId,
                candidate.SerialId));
        }

        var outcomes = await reservations.ReserveMany(reservationRequests, cancellationToken);

        for (var index = 0; index < outcomes.Count; index++)
        {
            var reservation = outcomes[index].Reservation;

            if (reservation is null)
            {
                continue;
            }

            var line = reservationLines[index];
            var requestLine = reservationRequests[index];
            var lineReservation = new SalesOrderLineReservation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SalesOrderLineId = line.Id,
                ReservationId = reservation.ReservationId,
                Quantity = Amounts.RoundQuantity(reservation.Quantity),
                LotId = requestLine.LotId,
                SerialId = requestLine.SerialId,
                CreatedAt = now
            };

            database.SalesOrderLineReservations.Add(lineReservation);
            reservationRows.Add(lineReservation);

            var updatedLine = line with
            {
                ReservationId = reservation.ReservationId,
                StorageLocationId = requestLine.StorageLocationId,
                LotId = requestLine.LotId,
                SerialId = requestLine.SerialId,
                ReservedQuantity = Amounts.RoundQuantity(line.ReservedQuantity + reservation.Quantity),
                BackorderQuantity = Math.Max(
                    0,
                    Amounts.RoundQuantity(
                        line.OrderedQuantity
                        - line.ReservedQuantity
                        - line.DeliveredQuantity
                        - reservation.Quantity
                        - line.CancelledQuantity))
            };

            SalesReservations.UpdateLine(database, updatedLine);
            linesById[line.Id] = updatedLine;
            changed = true;
        }

        var currentLines = lines
            .Select(line => linesById[line.Id])
            .OrderBy(x => x.LineNumber)
            .ToList();

        var nextStatus = OrderLifecycle.AfterReserve(currentLines, order.Status);

        if (!changed && nextStatus == order.Status)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(order.Version);
            return Results.Ok(SalesOrderQueries.View(order, currentLines));
        }

        if (nextStatus != order.Status)
        {
            OrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        SalesOutbox.Publish(
            database,
            tenantId,
            "SalesOrderReserved",
            eventId => new
            {
                eventId,
                tenantId,
                occurredAt = now,
                salesOrderId = order.Id,
                order.DocumentNumber,
                order.LegalEntityId,
                status = nextStatus,
                lines = currentLines.Select(x => new
                {
                    salesOrderLineId = x.Id,
                    reservationId = x.ReservationId,
                    x.LotId,
                    x.SerialId,
                    x.OrderedQuantity,
                    x.ReservedQuantity,
                    x.BackorderQuantity,
                    x.Uom
                })
            },
            now,
            SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "reserved",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    reserved = currentLines.Sum(x => x.ReservedQuantity),
                    backorder = currentLines.Sum(x => x.BackorderQuantity)
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, currentLines));
    }
}
