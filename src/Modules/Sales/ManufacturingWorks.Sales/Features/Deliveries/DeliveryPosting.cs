using System.Globalization;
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

internal static class DeliveryPosting
{
    internal static async Task<IResult> Confirm(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IItemCatalog items,
        ICustomerCreditSettings creditSettings,
        IWarehouseDirectory warehouses,
        ICustomerInvoicing invoicing,
        IStockMovementPostings movements,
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
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        DeliveryRequest delivery = null!;
        List<DeliveryRequestLine> deliveryLines = null!;
        CustomerInvoicePreparation invoicePreparation = null!;
        ConfirmedDeliveryEvent confirmedEvent = null!;
        DateTimeOffset goodsIssueAt = default;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            delivery = await DeliveryRequestQueries.LockAsync(
                database,
                tenantId,
                deliveryRequestId,
                cancellationToken);

            await scopeAuthorizer.DemandWarehouse(
                SalesPermissions.DeliveryManage,
                delivery.WarehouseId,
                cancellationToken);

            if (delivery.Status == DeliveryRequestStatuses.Confirmed)
            {
                await transaction.RollbackAsync(cancellationToken);
                var pendingRequest = await CustomerInvoiceRequestQueries.FindByDeliveryAsync(
                    database,
                    tenantId,
                    deliveryRequestId,
                    cancellationToken);

                if (pendingRequest is { Status: CustomerInvoiceRequestStatuses.Requested })
                {
                    var pendingLines = await CustomerInvoiceRequestQueries.LinesAsync(
                        database,
                        tenantId,
                        pendingRequest.Id,
                        cancellationToken);
                    var resumeEntity = await legalEntities.Get(pendingRequest.LegalEntityId, cancellationToken);
                    var resumeBusinessDate = Format.BusinessDate(resumeEntity.TimeZone, now);
                    var resumeAttempt = await CustomerInvoiceWorkflow.AttemptAsync(
                        invoicing,
                        pendingRequest,
                        resumeBusinessDate,
                        pendingLines,
                        delivery,
                        pendingRequest.FailureCode,
                        cancellationToken);
                    var resumeOutcome = await CustomerInvoiceWorkflow.ApplyAsync(
                        database,
                        tenantId,
                        pendingRequest.Id,
                        resumeAttempt,
                        pendingLines,
                        bumpOrderVersion: true,
                        bumpDeliveryVersion: true,
                        correlationId,
                        cancellationToken);

                    await auditTrail.Append(
                        new AuditEntry(
                            resumeOutcome.Posted ? "requested" : "failed",
                            "CustomerInvoiceRequest",
                            pendingRequest.Id,
                            pendingRequest.LegalEntityId,
                            null,
                            new
                            {
                                resumeOutcome.Request.InvoiceNumber,
                                resumeOutcome.Request.TotalAmount,
                                resumeOutcome.Request.Status,
                                resumeOutcome.Request.FailureCode,
                                deliveryRequestId = delivery.Id,
                            }),
                        cancellationToken);
                }

                var confirmed = await DeliveryRequestQueries.FindAsync(
                    database,
                    tenantId,
                    deliveryRequestId,
                    cancellationToken) ?? delivery;
                var confirmedLines = await DeliveryRequestQueries.LinesAsync(
                    database,
                    tenantId,
                    deliveryRequestId,
                    cancellationToken);

                context.SetVersionHeader(confirmed.Version);
                return Results.Ok(DeliveryRequestQueries.View(confirmed, confirmedLines));
            }

            request.RequireVersion(delivery.Version);

            if (delivery.Status != DeliveryRequestStatuses.Open)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                    $"A delivery request in {delivery.Status} cannot be confirmed.",
                    new Dictionary<string, string> { ["status"] = delivery.Status });
            }

            deliveryLines = await DeliveryRequestQueries.LockLinesAsync(
                database,
                tenantId,
                deliveryRequestId,
                cancellationToken);

            var order = await SalesOrderQueries.LockAsync(
                database,
                tenantId,
                delivery.SalesOrderId,
                cancellationToken);

            if (order.LegalEntityId != delivery.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_ORDER_MISMATCH,
                    "The delivery request does not belong to the order legal entity.",
                    new Dictionary<string, string>
                    {
                        ["deliveryRequestId"] = delivery.Id.ToString(),
                        ["legalEntityId"] = delivery.LegalEntityId.ToString(),
                    });
            }

            if (order.Status is not (SalesOrderStatuses.PartiallyReserved
                or SalesOrderStatuses.Reserved
                or SalesOrderStatuses.PartiallyDelivered
                or SalesOrderStatuses.PartiallyInvoiced))
            {
                throw new Rejection(
                    RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                    $"A sales order in {order.Status} cannot deliver.",
                    new Dictionary<string, string> { ["status"] = order.Status });
            }

            var orderLines = await SalesOrderQueries.LockLinesAsync(
                database,
                tenantId,
                order.Id,
                cancellationToken);
            var reservationProjection = await SalesReservations.ReconcileAsync(
                database,
                reservations,
                tenantId,
                order,
                orderLines,
                cancellationToken);

            if (reservationProjection.Changed)
            {
                await database.SaveChangesAsync(cancellationToken);
            }

            var currentOrderLines = reservationProjection.Lines.ToList();
            var orderLineById = currentOrderLines.ToDictionary(x => x.Id);
            var reservationsByLine = reservationProjection.Rows
                .GroupBy(x => x.SalesOrderLineId)
                .ToDictionary(
                    group => group.Key,
                    group => group
                        .OrderBy(x => x.CreatedAt)
                        .ThenBy(x => x.Id)
                        .Select(x => reservationProjection.Active[x.ReservationId])
                        .ToList());
            var requestedByOrderLine = deliveryLines
                .GroupBy(x => x.SalesOrderLineId)
                .ToDictionary(x => x.Key, x => Amounts.RoundQuantity(x.Sum(y => y.RequestedQuantity)));
            var itemSnapshots = (await items.GetMany(
                    tenantId,
                    deliveryLines.Select(x => x.ItemId).Distinct().ToArray(),
                    cancellationToken))
                .ToDictionary(x => x.ItemId);

            for (var index = 0; index < deliveryLines.Count; index++)
            {
                var line = deliveryLines[index];

                await SalesOrderLineValidation.EnsureWarehouseAsync(
                    warehouses,
                    scopeAuthorizer,
                    SalesPermissions.DeliveryManage,
                    tenantId,
                    delivery.LegalEntityId,
                    delivery.WarehouseId,
                    line.StorageLocationId,
                    $"lines[{index}]",
                    cancellationToken);

                if (!itemSnapshots.TryGetValue(line.ItemId, out var itemSnapshot))
                {
                    throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No item matches the identifier.");
                }

                SalesItems.EnsureTracking(
                    itemSnapshot,
                    line.RequestedQuantity,
                    line.LotId,
                    line.SerialId,
                    $"lines[{index}]");

                if (line.SerialId is { } serialId
                    && orderLineById.TryGetValue(line.SalesOrderLineId, out var orderLineForLine)
                    && orderLineForLine.SerialId is { } reservedSerialId
                    && serialId != reservedSerialId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_MISMATCH,
                        "The delivery serial number does not match the serial reserved for the sales order line.",
                        new Dictionary<string, string> { [$"lines[{index}].serialId"] = "Must match the reserved serial number." });
                }
            }

            foreach (var (orderLineId, requested) in requestedByOrderLine)
            {
                if (!orderLineById.TryGetValue(orderLineId, out var orderLine))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "The sales order line does not belong to this sales order.",
                        new Dictionary<string, string> { ["salesOrderLineId"] = orderLineId.ToString() });
                }

                var deliverable = Amounts.RoundQuantity(orderLine.ReservedQuantity);

                if (deliverable <= 0)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_RESERVATION_MISSING,
                        "Every delivery line requires an open stock reservation.",
                        new Dictionary<string, string> { ["salesOrderLineId"] = orderLineId.ToString() });
                }

                if (requested > deliverable)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DELIVERY_EXCEEDS_RESERVATION,
                        "The delivery quantity exceeds the reserved quantity of the line.",
                        new Dictionary<string, string>
                        {
                            ["salesOrderLineId"] = orderLineId.ToString(),
                            ["reserved"] = deliverable.ToString("0.000000"),
                            ["requested"] = requested.ToString("0.000000"),
                        });
                }
            }

            var remainingByReservation = reservationProjection.Active.ToDictionary(
                entry => entry.Key,
                entry => Amounts.RoundQuantity(entry.Value.RemainingQuantity));
            var movementLines = new List<StockMovementLine>(deliveryLines.Count);
            var movementSources = new List<Guid>(deliveryLines.Count);

            foreach (var line in deliveryLines)
            {
                var need = Amounts.RoundQuantity(line.RequestedQuantity);
                var candidates = reservationsByLine.GetValueOrDefault(line.SalesOrderLineId, [])
                    .Where(reservation => reservation.ItemId == line.ItemId
                        && reservation.WarehouseId == delivery.WarehouseId
                        && reservation.StorageLocationId == line.StorageLocationId
                        && reservation.LotId == line.LotId
                        && reservation.SerialId == line.SerialId);

                foreach (var reservation in candidates)
                {
                    if (need <= 0)
                    {
                        break;
                    }

                    var reservedLeft = remainingByReservation.GetValueOrDefault(reservation.ReservationId);
                    var take = Math.Min(need, reservedLeft);

                    if (take <= 0)
                    {
                        continue;
                    }

                    movementLines.Add(new StockMovementLine(
                        ItemId: line.ItemId,
                        Quantity: take,
                        Uom: line.Uom,
                        WarehouseId: delivery.WarehouseId,
                        StorageLocationId: line.StorageLocationId,
                        LotId: line.LotId,
                        SerialId: line.SerialId,
                        ReservationId: reservation.ReservationId));
                    movementSources.Add(line.Id);
                    remainingByReservation[reservation.ReservationId] = Amounts.RoundQuantity(reservedLeft - take);
                    need = Amounts.RoundQuantity(need - take);
                }

                if (need > 0)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DELIVERY_EXCEEDS_RESERVATION,
                        "The delivery line is not covered by open reservations on its stock key.",
                        new Dictionary<string, string>
                        {
                            ["salesOrderLineId"] = line.SalesOrderLineId.ToString(),
                            ["uncovered"] = need.ToString("0.000000"),
                        });
                }
            }

            var movement = await movements.PostGoodsIssue(
                new StockMovementRequest(
                    $"sales-issue:{delivery.Id}",
                    delivery.LegalEntityId,
                    new DocumentReference("Sales", "delivery", delivery.Id)
                    {
                        DocumentNumber = delivery.DocumentNumber,
                        Version = delivery.Version,
                    },
                    movementLines),
                cancellationToken);
            goodsIssueAt = DateTimeOffset.UtcNow;

            if (movement.Lines.Count != movementLines.Count)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_ISSUE_MISMATCH,
                    "The Inventory issue result did not report one line per requested delivery movement line.",
                    new Dictionary<string, string>
                    {
                        ["expectedLines"] = movementLines.Count.ToString(CultureInfo.InvariantCulture),
                        ["returnedLines"] = movement.Lines.Count.ToString(CultureInfo.InvariantCulture),
                    });
            }

            var movementByIndex = movement.Lines
                .GroupBy(x => x.LineIndex)
                .ToDictionary(group => group.Key, group => group.Single());
            var deliveredByDeliveryLine = deliveryLines.ToDictionary(x => x.Id, _ => 0m);
            var deliveredByOrderLine = currentOrderLines.ToDictionary(x => x.Id, _ => 0m);

            for (var index = 0; index < movementLines.Count; index++)
            {
                var requestedLine = movementLines[index];

                if (!movementByIndex.TryGetValue(index, out var resultLine))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DELIVERY_ISSUE_MISMATCH,
                        "The Inventory issue result omitted a requested delivery movement line.",
                        new Dictionary<string, string>
                        {
                            ["lineIndex"] = index.ToString(CultureInfo.InvariantCulture),
                        });
                }

                var requestedQuantity = Amounts.RoundQuantity(requestedLine.Quantity);
                var acceptedQuantity = Amounts.RoundQuantity(resultLine.AcceptedQuantity);
                var rejectedQuantity = Amounts.RoundQuantity(resultLine.RejectedQuantity);

                if (acceptedQuantity != requestedQuantity
                    || rejectedQuantity != 0m
                    || resultLine.ItemId != requestedLine.ItemId
                    || resultLine.WarehouseId != requestedLine.WarehouseId
                    || resultLine.StorageLocationId != requestedLine.StorageLocationId
                    || resultLine.LotId != requestedLine.LotId
                    || resultLine.SerialId != requestedLine.SerialId)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DELIVERY_ISSUE_MISMATCH,
                        "The Inventory issue result quantity or stock key differs from the requested delivery movement.",
                        new Dictionary<string, string>
                        {
                            ["lineIndex"] = index.ToString(CultureInfo.InvariantCulture),
                            ["requested"] = requestedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["accepted"] = acceptedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["rejected"] = rejectedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        });
                }

                var deliveryLineId = movementSources[index];
                deliveredByDeliveryLine[deliveryLineId] = Amounts.RoundQuantity(
                    deliveredByDeliveryLine[deliveryLineId] + acceptedQuantity);
            }

            for (var index = 0; index < deliveryLines.Count; index++)
            {
                var line = deliveryLines[index];
                var deliveredQuantity = deliveredByDeliveryLine[line.Id];

                if (Amounts.RoundQuantity(line.RequestedQuantity) != deliveredQuantity)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DELIVERY_ISSUE_MISMATCH,
                        "The accepted delivery quantity differs from the requested delivery line quantity.",
                        new Dictionary<string, string>
                        {
                            ["deliveryRequestLineId"] = line.Id.ToString(),
                            ["requested"] = Amounts.RoundQuantity(line.RequestedQuantity).ToString("0.000000", CultureInfo.InvariantCulture),
                            ["accepted"] = deliveredQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        });
                }

                var updatedLine = line with { DeliveredQuantity = deliveredQuantity };
                database.Entry(line).CurrentValues.SetValues(updatedLine);
                deliveryLines[index] = updatedLine;
                deliveredByOrderLine[line.SalesOrderLineId] = Amounts.RoundQuantity(
                    deliveredByOrderLine[line.SalesOrderLineId] + deliveredQuantity);
            }

            (invoicePreparation, confirmedEvent) = await FinalizeConfirmedDeliveryAsync(
                database,
                reservations,
                items,
                creditSettings,
                legalEntities,
                tenantId,
                session.UserId,
                now,
                goodsIssueAt,
                order,
                delivery,
                deliveryLines,
                currentOrderLines,
                deliveredByOrderLine,
                movement.PostingId,
                movement.DocumentNumber,
                cancellationToken);

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var attemptEntity = await legalEntities.Get(delivery.LegalEntityId, cancellationToken);
        var attemptBusinessDate = Format.BusinessDate(attemptEntity.TimeZone, goodsIssueAt);
        var attempt = await CustomerInvoiceWorkflow.AttemptAsync(
            invoicing,
            invoicePreparation.Request,
            attemptBusinessDate,
            invoicePreparation.Lines,
            delivery,
            invoicePreparation.FailureCode,
            cancellationToken);
        var outcome = await CustomerInvoiceWorkflow.ApplyAsync(
            database,
            tenantId,
            invoicePreparation.Request.Id,
            attempt,
            invoicePreparation.Lines,
            bumpOrderVersion: false,
            bumpDeliveryVersion: false,
            correlationId,
            cancellationToken,
            confirmedEvent);

        await auditTrail.Append(
            new AuditEntry(
                "confirmed",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                new { status = delivery.Status, delivery.Version },
                new
                {
                    status = DeliveryRequestStatuses.Confirmed,
                    version = delivery.Version + 1,
                    goodsIssueAt,
                    goodsIssueDate = confirmedEvent.GoodsIssueDate,
                    stockPostingId = confirmedEvent.StockPostingId,
                    invoiceId = outcome.Request.InvoiceId,
                    orderStatus = outcome.OrderStatus,
                }),
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                outcome.Posted ? "requested" : "failed",
                "CustomerInvoiceRequest",
                invoicePreparation.Request.Id,
                invoicePreparation.Request.LegalEntityId,
                null,
                new
                {
                    outcome.Request.InvoiceNumber,
                    outcome.Request.TotalAmount,
                    outcome.Request.Status,
                    outcome.Request.FailureCode,
                    deliveryRequestId = delivery.Id,
                }),
            cancellationToken);

        var finalDelivery = await database.DeliveryRequests
            .AsNoTracking()
            .FirstAsync(
                x => x.TenantId == tenantId && x.Id == deliveryRequestId,
                cancellationToken);
        var finalLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            deliveryRequestId,
            cancellationToken);

        context.SetVersionHeader(finalDelivery.Version);
        return Results.Ok(DeliveryRequestQueries.View(finalDelivery, finalLines));
    }

    internal static async Task<(CustomerInvoicePreparation InvoicePreparation, ConfirmedDeliveryEvent ConfirmedEvent)> FinalizeConfirmedDeliveryAsync(
        SalesDbContext database,
        IStockReservations reservations,
        IItemCatalog items,
        ICustomerCreditSettings creditSettings,
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid actorUserId,
        DateTimeOffset now,
        DateTimeOffset goodsIssueAt,
        SalesOrder order,
        DeliveryRequest delivery,
        List<DeliveryRequestLine> deliveryLines,
        List<SalesOrderLine> currentOrderLines,
        Dictionary<Guid, decimal> deliveredByOrderLine,
        Guid stockPostingId,
        string stockPostingNumber,
        CancellationToken cancellationToken)
    {
        var refreshedProjection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            currentOrderLines,
            cancellationToken);
        currentOrderLines = refreshedProjection.Lines.ToList();
        var orderLineById = currentOrderLines.ToDictionary(x => x.Id);

        foreach (var (orderLineId, deliveredIncrement) in deliveredByOrderLine)
        {
            var line = orderLineById[orderLineId];
            var deliveredQuantity = Amounts.RoundQuantity(line.DeliveredQuantity + deliveredIncrement);
            var updatedLine = line with
            {
                DeliveredQuantity = deliveredQuantity,
                BackorderQuantity = Math.Max(
                    0,
                    Amounts.RoundQuantity(
                        line.OrderedQuantity
                        - line.ReservedQuantity
                        - deliveredQuantity
                        - line.CancelledQuantity)),
            };

            SalesReservations.UpdateLine(database, updatedLine);
            orderLineById[orderLineId] = updatedLine;
        }

        var updatedOrderLines = orderLineById.Values.ToList();
        var nextStatus = OrderLifecycle.AfterFulfillment(updatedOrderLines, order.Status);

        if (nextStatus != order.Status)
        {
            OrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var entity = await legalEntities.Get(delivery.LegalEntityId, cancellationToken);
        var goodsIssueDate = Format.BusinessDate(entity.TimeZone, goodsIssueAt);
        var invoicePreparation = await CustomerInvoiceWorkflow.PrepareAsync(
            items,
            creditSettings,
            tenantId,
            actorUserId,
            now,
            goodsIssueDate,
            goodsIssueDate,
            order,
            delivery,
            deliveryLines,
            null,
            null,
            cancellationToken);
        await CustomerInvoiceWorkflow.PersistRequestedAsync(
            database,
            invoicePreparation,
            replaceExisting: false,
            cancellationToken);

        var updatedDelivery = delivery with
        {
            Version = delivery.Version + 1,
            Status = DeliveryRequestStatuses.Confirmed,
            ConfirmedAt = now,
            GoodsIssueAt = goodsIssueAt,
            GoodsIssueDate = goodsIssueDate,
            StockPostingId = stockPostingId,
            StockPostingNumber = stockPostingNumber,
            InvoiceDate = invoicePreparation.Request.InvoiceDate,
            UpdatedAt = now,
        };

        database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);

        var confirmedEvent = new ConfirmedDeliveryEvent(
            delivery.Id,
            delivery.DocumentNumber,
            order.Id,
            order.DocumentNumber,
            delivery.LegalEntityId,
            order.CustomerId,
            delivery.WarehouseId,
            delivery.ShipDate,
            stockPostingId,
            stockPostingNumber,
            now,
            goodsIssueAt,
            goodsIssueDate,
            deliveryLines.ToList());

        return (invoicePreparation, confirmedEvent);
    }
}
