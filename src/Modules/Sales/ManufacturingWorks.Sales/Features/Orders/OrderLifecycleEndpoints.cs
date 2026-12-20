using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class OrderLifecycleEndpoints
{
    internal static async Task<IResult> Confirm(
        Guid salesOrderId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IItemCatalog items,
        ICreditExposureReader creditExposure,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<ConfirmSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status != SalesOrderStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                $"A sales order in {order.Status} cannot be confirmed.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);

        if (order.SourceQuotationId is { } quotationId)
        {
            var quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");

            if (quotation.Status != QuotationStatuses.Accepted)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUOTATION_NOT_ACCEPTED,
                    "The source quotation was not accepted.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotationId.ToString() });
            }

            var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);

            if (Format.BusinessDate(entity.TimeZone, now) > quotation.ValidityEndDate)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUOTATION_EXPIRED,
                    "The source quotation passed its validity end date.",
                    new Dictionary<string, string> { ["validityEndDate"] = quotation.ValidityEndDate.ToString("yyyy-MM-dd") });
            }
        }

        await SalesPartners.EnsureCustomerAsync(
            partners,
            customerCreditSettings,
            order.CustomerId,
            order.LegalEntityId,
            cancellationToken);

        foreach (var line in lines)
        {
            await SalesItems.EnsureSellableAsync(items, line.ItemId, order.LegalEntityId, cancellationToken);
        }

        var exposure = await CreditCheck.RequireAsync(
            creditExposure,
            tenantId,
            order.CustomerId,
            order.LegalEntityId,
            cancellationToken);

        var observedExposure = Amounts.RoundMoney(exposure.Exposure);
        var projectedExposure = Amounts.RoundMoney(observedExposure + order.TotalAmount);
        var creditBlocked = exposure.CustomerInactive || projectedExposure > exposure.CreditLimit;

        var overrideActorId = (Guid?)null;
        var overrideReason = (string?)null;

        if (creditBlocked)
        {
            var canCreditOverride = await scopeAuthorizer.Allows(SalesPermissions.CreditOverride, order.LegalEntityId, cancellationToken);
            var reason = canCreditOverride
                ? Format.Text(body?.OverrideReason, "overrideReason", 500, false)
                : "";

            if (reason.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.SALES_CREDIT_BLOCKED,
                    exposure.CustomerInactive
                        ? "The customer profile is inactive for the legal entity."
                        : "The order would exceed the credit limit for the legal entity.",
                    new Dictionary<string, string>
                    {
                        ["exposure"] = projectedExposure.ToString("0.0000"),
                        ["creditLimit"] = exposure.CreditLimit.ToString("0.0000"),
                        ["customerInactive"] = exposure.CustomerInactive ? "true" : "false",
                    });
            }

            overrideReason = reason;
            overrideActorId = session.UserId;
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = SalesOrderStatuses.Confirmed,
            CreditExposure = observedExposure,
            CreditLimit = exposure.CreditLimit,
            CreditDecision = creditBlocked ? "blocked" : "approved",
            CreditObservedAt = now,
            CreditOverrideActorId = overrideActorId,
            CreditOverrideReason = overrideReason,
            ConfirmedAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesOrderConfirmed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesOrderId = order.Id,
                    order.DocumentNumber,
                    order.LegalEntityId,
                    order.CustomerId,
                    confirmedAt = now,
                    order.Currency,
                    order.TotalAmount,
                    credit = new
                    {
                        exposure = observedExposure,
                        projectedExposure,
                        creditLimit = exposure.CreditLimit,
                        decision = updated.CreditDecision,
                        observedAt = now,
                        overrideActorId,
                        overrideReason,
                    },
                    lines = lines.Select(x => new
                    {
                        x.ItemId,
                        quantity = x.OrderedQuantity,
                        x.LotId,
                        x.SerialId,
                        x.Uom,
                        x.RequiredDate,
                        x.UnitPrice,
                        x.Currency,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "confirmed",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    credit = updated.CreditDecision,
                    overrideActorId,
                    overrideReason,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, lines));
    }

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
                new Dictionary<string, string> { ["status"] = order.Status });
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
            var remaining = Amounts.RoundQuantity(
                line.OrderedQuantity - line.ReservedQuantity - line.DeliveredQuantity - line.CancelledQuantity);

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
                    new Dictionary<string, string> { ["salesOrderLineId"] = line.Id.ToString() });
            }

            candidates.Add((line, storageLocationId.Value, lotId, serialId, remaining));
        }

        var candidateItemIds = candidates.Select(x => x.Line.ItemId).Distinct().ToArray();
        var itemSnapshots = new Dictionary<Guid, ItemSnapshot>();
        var availabilityByItem = new Dictionary<Guid, List<StockAvailability>>();

        if (candidateItemIds.Length > 0)
        {
            foreach (var item in await items.GetMany(candidateItemIds, cancellationToken))
            {
                itemSnapshots[item.ItemId] = item;
            }

            foreach (var group in (await availability.GetMany(order.LegalEntityId, candidateItemIds, cancellationToken)).GroupBy(x => x.ItemId))
            {
                availabilityByItem[group.Key] = group.ToList();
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
                var rows = availabilityByItem.GetValueOrDefault(candidate.Line.ItemId) ?? [];
                var available = Amounts.RoundQuantity(rows
                    .Where(x => x.WarehouseId == candidate.Line.WarehouseId
                        && x.StorageLocationId == candidate.StorageLocationId
                        && x.LotId == candidate.LotId
                        && x.SerialId == candidate.SerialId)
                    .Sum(x => x.Available));

                if (!string.Equals(item.BaseUom, candidate.Line.Uom, StringComparison.OrdinalIgnoreCase))
                {
                    available = converter is null
                        ? candidate.Quantity
                        : Amounts.RoundQuantity(
                            await converter.Convert(available, item.BaseUom, candidate.Line.Uom, item.ItemId, cancellationToken));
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
                    Version = order.Version,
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
                CreatedAt = now,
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
                        - line.CancelledQuantity)),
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
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesOrderReserved",
                new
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
                        x.Uom,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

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
                    backorder = currentLines.Sum(x => x.BackorderQuantity),
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, currentLines));
    }

    internal static async Task<IResult> Cancel(
        Guid salesOrderId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<CancelSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status == SalesOrderStatuses.Cancelled)
        {
            await transaction.RollbackAsync(cancellationToken);
            var cancelledLines = await SalesOrderQueries.LinesAsync(database, tenantId, salesOrderId, cancellationToken);
            context.SetVersionHeader(order.Version);
            return Results.Ok(SalesOrderQueries.View(order, cancelledLines));
        }

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);

        if (lines.Any(x => x.DeliveredQuantity > 0))
        {
            throw new Rejection(
                SalesRejections.OrderHasDeliveries,
                "A sales order with a posted goods issue cannot be cancelled.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        OrderLifecycle.EnsureTransition(order.Status, SalesOrderStatuses.Cancelled);

        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            lines,
            cancellationToken);
        lines = projection.Lines.ToList();
        var reservationRows = projection.Rows.ToList();
        var released = 0;

        foreach (var row in reservationRows)
        {
            if (row.Quantity <= 0)
            {
                continue;
            }

            await reservations.Release(row.ReservationId, cancellationToken);
            released++;
        }

        if (reservationRows.Count > 0)
        {
            database.SalesOrderLineReservations.RemoveRange(reservationRows);
        }

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var cancelledQuantity = Math.Max(
                0,
                Amounts.RoundQuantity(
                    line.OrderedQuantity - line.DeliveredQuantity - line.CancelledQuantity));

            var updatedLine = line with
            {
                CancelledQuantity = Amounts.RoundQuantity(line.CancelledQuantity + cancelledQuantity),
                ReservedQuantity = 0,
                BackorderQuantity = 0,
                ReservationId = null,
            };

            SalesReservations.UpdateLine(database, updatedLine);
            lines[index] = updatedLine;
        }

        var reason = Format.Text(body?.Reason, "reason", 500, false);
        var updated = order with
        {
            Version = order.Version + 1,
            Status = SalesOrderStatuses.Cancelled,
            CancellationReason = reason.Length == 0 ? null : reason,
            CancelledAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var currentLines = lines
            .OrderBy(x => x.LineNumber)
            .ToList();

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesOrderCancelled",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesOrderId = order.Id,
                    order.DocumentNumber,
                    order.LegalEntityId,
                    reason = updated.CancellationReason,
                    actorUserId = session.UserId,
                    cancelledAt = now,
                    releasedReservations = released,
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, reason = updated.CancellationReason, released }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, currentLines));
    }

}
