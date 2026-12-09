using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Sales;

internal static class OrderLifecycle
{
    private static readonly IReadOnlyDictionary<string, string[]> Transitions =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [SalesOrderStatuses.Draft] = [SalesOrderStatuses.Confirmed, SalesOrderStatuses.Cancelled],
            [SalesOrderStatuses.Confirmed] =
            [
                SalesOrderStatuses.PartiallyReserved,
                SalesOrderStatuses.Reserved,
                SalesOrderStatuses.Rejected,
                SalesOrderStatuses.Cancelled,
            ],
            [SalesOrderStatuses.PartiallyReserved] =
            [
                SalesOrderStatuses.Reserved,
                SalesOrderStatuses.PartiallyDelivered,
            ],
            [SalesOrderStatuses.Reserved] =
            [
                SalesOrderStatuses.PartiallyDelivered,
                SalesOrderStatuses.Delivered,
            ],
            [SalesOrderStatuses.PartiallyDelivered] =
            [
                SalesOrderStatuses.Delivered,
                SalesOrderStatuses.Cancelled,
            ],
            [SalesOrderStatuses.Delivered] =
            [
                SalesOrderStatuses.PartiallyInvoiced,
                SalesOrderStatuses.Invoiced,
            ],
            [SalesOrderStatuses.PartiallyInvoiced] = [SalesOrderStatuses.Invoiced],
            [SalesOrderStatuses.Invoiced] = [SalesOrderStatuses.Completed],
            [SalesOrderStatuses.Completed] = [],
            [SalesOrderStatuses.Rejected] = [],
            [SalesOrderStatuses.Cancelled] = [],
        };

    internal static void EnsureTransition(string from, string to)
    {
        if (Transitions.TryGetValue(from, out var allowed) && allowed.Contains(to, StringComparer.Ordinal))
        {
            return;
        }

        throw new Rejection(
            "SALES_ORDER_TRANSITION_INVALID",
            $"A sales order cannot move from {from} to {to}.",
            new Dictionary<string, string> { ["status"] = from, ["targetStatus"] = to });
    }

    internal static string AfterReserve(IEnumerable<SalesOrderLine> lines, string current)
    {
        var rows = lines.ToList();
        var allCovered = rows.All(x => x.ReservedQuantity + x.DeliveredQuantity + x.CancelledQuantity >= x.OrderedQuantity);
        var anyReserved = rows.Any(x => x.ReservedQuantity > 0);

        if (current == SalesOrderStatuses.Cancelled || current == SalesOrderStatuses.Rejected)
        {
            return current;
        }

        if (allCovered && current is SalesOrderStatuses.Confirmed or SalesOrderStatuses.PartiallyReserved or SalesOrderStatuses.Reserved)
        {
            return SalesOrderStatuses.Reserved;
        }

        if (anyReserved && current is SalesOrderStatuses.Confirmed or SalesOrderStatuses.PartiallyReserved)
        {
            return SalesOrderStatuses.PartiallyReserved;
        }

        return current;
    }

    internal static string AfterDelivery(
        IEnumerable<SalesOrderLine> lines,
        string current,
        bool allInvoiced)
    {
        var rows = lines.ToList();
        var anyDelivered = rows.Any(x => x.DeliveredQuantity > 0);
        var allDelivered = rows.All(x => x.DeliveredQuantity + x.CancelledQuantity >= x.OrderedQuantity);

        if (!anyDelivered)
        {
            return current;
        }

        if (!allDelivered)
        {
            return current is SalesOrderStatuses.Reserved or SalesOrderStatuses.PartiallyReserved
                ? SalesOrderStatuses.PartiallyDelivered
                : current;
        }

        var delivered = SalesOrderStatuses.Delivered;

        return allInvoiced ? SalesOrderStatuses.Invoiced : delivered;
    }
}

internal static class OrderLifecycleEndpoints
{
    internal static async Task<IResult> Confirm(
        Guid salesOrderId,
        SalesDbContext database,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IItemCatalog items,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.OrderApprove);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<ConfirmSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);
        SalesRequest.RequireVersion(request, order.Version);

        if (order.Status != SalesOrderStatuses.Draft)
        {
            throw new Rejection(
                "SALES_ORDER_TRANSITION_INVALID",
                $"A sales order in {order.Status} cannot be confirmed.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);

        if (order.SourceQuotationId is { } quotationId)
        {
            var quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No quotation matches the identifier.");

            if (quotation.Status != QuotationStatuses.Accepted)
            {
                throw new Rejection(
                    "SALES_QUOTATION_NOT_ACCEPTED",
                    "The source quotation was not accepted.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotationId.ToString() });
            }

            var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);

            if (SalesFormat.BusinessDate(entity.TimeZone, now) > quotation.ValidityEndDate)
            {
                throw new Rejection(
                    "SALES_QUOTATION_EXPIRED",
                    "The source quotation passed its validity end date.",
                    new Dictionary<string, string> { ["validityEndDate"] = quotation.ValidityEndDate.ToString("yyyy-MM-dd") });
            }
        }

        await SalesPartners.EnsureCustomerAsync(partners, order.CustomerId, cancellationToken);

        foreach (var line in lines)
        {
            await SalesItems.EnsureSellableAsync(items, line.ItemId, order.LegalEntityId, cancellationToken);
        }

        var exposure = await CreditCheck.RequireAsync(
            services,
            order.CustomerId,
            order.LegalEntityId,
            cancellationToken);

        var projectedExposure = SalesFormat.RoundMoney(exposure.Exposure + order.TotalAmount);
        var creditBlocked = exposure.CustomerInactive || projectedExposure > exposure.CreditLimit;

        var overrideActorId = (Guid?)null;
        var overrideReason = (string?)null;

        if (creditBlocked)
        {
            var reason = session.Holds(SalesPermissions.OrderApprove)
                ? SalesFormat.Text(body?.OverrideReason, "overrideReason", 500, false)
                : "";

            if (reason.Length == 0)
            {
                throw new Rejection(
                    "SALES_CREDIT_BLOCKED",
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
            CreditExposure = projectedExposure,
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
                        exposure = projectedExposure,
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
                        x.Uom,
                        x.RequiredDate,
                        x.UnitPrice,
                        x.Currency,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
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

        SalesRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, lines));
    }

    internal static async Task<IResult> Reserve(
        Guid salesOrderId,
        SalesDbContext database,
        IItemCatalog items,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<ReserveSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);
        SalesRequest.RequireVersion(request, order.Version);

        if (order.Status is not (SalesOrderStatuses.Confirmed
            or SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved))
        {
            throw new Rejection(
                "SALES_ORDER_TRANSITION_INVALID",
                $"A sales order in {order.Status} cannot reserve stock.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);
        var requested = (body?.Lines ?? [])
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(x => x.Key, x => x.Last());

        var reservations = services.GetService<IStockReservations>();
        var availability = services.GetService<IStockAvailabilityReader>();
        var converter = services.GetService<IUomConverter>();
        var expiryDays = SalesSettings.ReservationExpiryDays(configuration);
        var changed = false;

        if (reservations is null
            && lines.Any(x => SalesFormat.RoundQuantity(
                x.OrderedQuantity - x.ReservedQuantity - x.DeliveredQuantity - x.CancelledQuantity) > 0))
        {
            throw new Rejection(
                "SALES_INVENTORY_UNAVAILABLE",
                "The Inventory module does not expose stock reservations.");
        }

        foreach (var line in lines)
        {
            var remaining = SalesFormat.RoundQuantity(
                line.OrderedQuantity - line.ReservedQuantity - line.DeliveredQuantity - line.CancelledQuantity);

            if (remaining <= 0 || line.ReservationId is not null)
            {
                continue;
            }

            requested.TryGetValue(line.Id, out var overrideLine);
            var storageLocationId = overrideLine?.StorageLocationId ?? line.StorageLocationId;
            var lotId = overrideLine?.LotId ?? line.LotId;

            if (storageLocationId is null || storageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    "SALES_STORAGE_LOCATION_REQUIRED",
                    "A storage location is required before stock can be reserved.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = line.Id.ToString() });
            }

            var quantity = remaining;

            if (availability is not null)
            {
                var rows = await availability.Get(
                    new StockAvailabilityQuery(
                        order.LegalEntityId,
                        line.ItemId,
                        line.WarehouseId,
                        storageLocationId,
                        lotId),
                    cancellationToken);

                var available = SalesFormat.RoundQuantity(rows.Sum(x => x.Available));
                var item = await items.Get(line.ItemId, cancellationToken);

                if (!string.Equals(item.BaseUom, line.Uom, StringComparison.OrdinalIgnoreCase))
                {
                    available = converter is null
                        ? quantity
                        : SalesFormat.RoundQuantity(
                            await converter.Convert(available, item.BaseUom, line.Uom, line.ItemId, cancellationToken));
                }

                quantity = Math.Min(remaining, available);
            }

            if (quantity <= 0)
            {
                continue;
            }

            var reservation = await ReserveOnceAsync(
                reservations!,
                new ReservationRequest(
                    $"sales-reserve:{order.Id}:{line.Id}",
                    order.LegalEntityId,
                    line.ItemId,
                    line.WarehouseId,
                    storageLocationId.Value,
                    quantity,
                    line.Uom,
                    new DocumentReference("Sales", "sales_order", order.Id)
                    {
                        DocumentNumber = order.DocumentNumber,
                        Version = order.Version,
                    },
                    now.AddDays(expiryDays),
                    lotId),
                cancellationToken);

            if (reservation is null)
            {
                continue;
            }

            var updatedLine = line with
            {
                ReservationId = reservation.ReservationId,
                StorageLocationId = storageLocationId,
                LotId = lotId,
                ReservedQuantity = SalesFormat.RoundQuantity(line.ReservedQuantity + reservation.Quantity),
                BackorderQuantity = Math.Max(
                    0,
                    SalesFormat.RoundQuantity(
                        line.OrderedQuantity
                        - line.ReservedQuantity
                        - line.DeliveredQuantity
                        - reservation.Quantity
                        - line.CancelledQuantity)),
            };

            database.Entry(line).CurrentValues.SetValues(updatedLine);
            changed = true;
        }

        var currentLines = await database.SalesOrderLines
            .Where(x => x.TenantId == tenantId && x.SalesOrderId == order.Id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

        var nextStatus = OrderLifecycle.AfterReserve(currentLines, order.Status);

        if (!changed && nextStatus == order.Status)
        {
            await transaction.RollbackAsync(cancellationToken);
            SalesRequest.SetVersionHeader(context, order.Version);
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
                        x.OrderedQuantity,
                        x.ReservedQuantity,
                        x.BackorderQuantity,
                        x.Uom,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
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

        SalesRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, currentLines));
    }

    internal static async Task<IResult> Cancel(
        Guid salesOrderId,
        SalesDbContext database,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<CancelSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);
        SalesRequest.RequireVersion(request, order.Version);

        if (order.Status == SalesOrderStatuses.Cancelled)
        {
            await transaction.RollbackAsync(cancellationToken);
            var cancelledLines = await SalesOrderQueries.LinesAsync(database, tenantId, salesOrderId, cancellationToken);
            SalesRequest.SetVersionHeader(context, order.Version);
            return Results.Ok(SalesOrderQueries.View(order, cancelledLines));
        }

        OrderLifecycle.EnsureTransition(order.Status, SalesOrderStatuses.Cancelled);

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);

        if (lines.Any(x => x.DeliveredQuantity > 0))
        {
            session.Demand(SalesPermissions.OrderApprove);
        }

        var release = services.GetService<IStockReservations>();
        var released = 0;

        if (lines.Any(x => x.ReservedQuantity > 0) && release is null)
        {
            throw new Rejection(
                "SALES_INVENTORY_UNAVAILABLE",
                "The Inventory module does not expose stock reservations.");
        }

        foreach (var line in lines)
        {
            if (line.ReservationId is { } reservationId && line.ReservedQuantity > 0)
            {
                await release!.Release(reservationId, cancellationToken);
                released++;
            }

            var cancelledQuantity = Math.Max(
                0,
                SalesFormat.RoundQuantity(
                    line.OrderedQuantity - line.DeliveredQuantity - line.CancelledQuantity));

            var updatedLine = line with
            {
                CancelledQuantity = SalesFormat.RoundQuantity(line.CancelledQuantity + cancelledQuantity),
                ReservedQuantity = 0,
                BackorderQuantity = 0,
            };

            database.Entry(line).CurrentValues.SetValues(updatedLine);
        }

        var reason = SalesFormat.Text(body?.Reason, "reason", 500, false);
        var updated = order with
        {
            Version = order.Version + 1,
            Status = SalesOrderStatuses.Cancelled,
            CancellationReason = reason.Length == 0 ? null : reason,
            CancelledAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var currentLines = await database.SalesOrderLines
            .Where(x => x.TenantId == tenantId && x.SalesOrderId == order.Id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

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
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "cancelled",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, reason = updated.CancellationReason, released }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, currentLines));
    }

    private static async Task<Reservation?> ReserveOnceAsync(
        IStockReservations reservations,
        ReservationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await reservations.Reserve(request, cancellationToken);
        }
        catch (Rejection rejection) when (rejection.Code == "INVENTORY_INSUFFICIENT_AVAILABLE")
        {
            return null;
        }
        catch (Rejection rejection) when (rejection.Code == "INVENTORY_CONCURRENCY_CONFLICT")
        {
            try
            {
                return await reservations.Reserve(request, cancellationToken);
            }
            catch (Rejection retry) when (retry.Code == "INVENTORY_INSUFFICIENT_AVAILABLE")
            {
                return null;
            }
        }
    }
}
