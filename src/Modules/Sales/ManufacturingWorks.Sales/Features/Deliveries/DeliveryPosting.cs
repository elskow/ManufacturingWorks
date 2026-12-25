using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Sales;

internal static class DeliveryPosting
{
    private const string ShipOperation = "sales_delivery_ship";

    internal static Task<IResult> Confirm(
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
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        DispatchAsync(
            deliveryRequestId,
            database,
            scopeAuthorizer,
            legalEntities,
            items,
            creditSettings,
            warehouses,
            invoicing,
            movements,
            reservations,
            numbering,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            context,
            cancellationToken,
            ship: false,
            configuration: null);

    internal static Task<IResult> Ship(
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
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        DispatchAsync(
            deliveryRequestId,
            database,
            scopeAuthorizer,
            legalEntities,
            items,
            creditSettings,
            warehouses,
            invoicing,
            movements,
            reservations,
            numbering,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            context,
            cancellationToken,
            ship: true,
            configuration);

    private static async Task<IResult> DispatchAsync(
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
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken,
        bool ship,
        IConfiguration? configuration)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var targetStatus = ship ? DeliveryRequestStatuses.Delivered : DeliveryRequestStatuses.Confirmed;
        var shipIdempotencyKey = ship ? request.IdempotencyKey() : null;
        DeliveryRequest delivery = null!;
        List<DeliveryRequestLine> deliveryLines = null!;
        CustomerInvoicePreparation invoicePreparation = null!;
        ConfirmedDeliveryEvent confirmedEvent = null!;
        ShipmentDispatchSync? shipmentSync = null;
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

            if (shipIdempotencyKey is not null)
            {
                var usedKey = await database.IdempotencyKeys
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId
                            && x.Operation == ShipOperation
                            && x.Key == shipIdempotencyKey,
                        cancellationToken);

                if (usedKey is not null && usedKey.ResourceId != deliveryRequestId)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_IDEMPOTENCY_KEY_REUSED,
                        "The idempotency key was used for another delivery request.",
                        new Dictionary<string, string> { ["Idempotency-Key"] = "Use a new key for another delivery." });
                }
            }

            if (DeliveryRequestStatuses.IsIssued(delivery.Status) || delivery.StockPostingId is not null)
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
                                deliveryRequestId = delivery.Id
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
                var confirmedProgress = await DeliveryFulfillmentQueries.ProgressAsync(
                    database,
                    tenantId,
                    [deliveryRequestId],
                    cancellationToken);

                context.SetVersionHeader(confirmed.Version);
                return Results.Ok(DeliveryRequestQueries.View(
                    confirmed,
                    confirmedLines,
                    confirmedProgress.GetValueOrDefault(deliveryRequestId)));
            }

            request.RequireVersion(delivery.Version);

            var allowedStatus = ship
                ? delivery.Status is DeliveryRequestStatuses.PackedReady or DeliveryRequestStatuses.Packed
                : delivery.Status == DeliveryRequestStatuses.Open;

            if (!allowedStatus)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                    $"A delivery request in {delivery.Status} cannot be {(ship ? "shipped" : "confirmed")}.",
                    new Dictionary<string, string> { ["status"] = delivery.Status });
            }

            if (!ship)
            {
                var activePickTask = await database.PickTasks
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && x.DeliveryRequestId == deliveryRequestId
                        && (x.Status == PickTaskStatuses.Open || x.Status == PickTaskStatuses.InProgress))
                    .Select(x => new { x.Id, x.Number })
                    .FirstOrDefaultAsync(cancellationToken);

                if (activePickTask is not null)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_PICK_TASK_NOT_COMPLETE,
                        "A delivery with an active pick task cannot be confirmed directly; complete or cancel the pick task.",
                        new Dictionary<string, string>
                        {
                            ["pickTaskId"] = activePickTask.Id.ToString(),
                            ["number"] = activePickTask.Number
                        });
                }
            }

            if (ship)
            {
                if (SalesSettings.RequirePacking(configuration!) && delivery.Status != DeliveryRequestStatuses.Packed)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_PACKING_INCOMPLETE,
                        "The delivery must be fully packed before it can be shipped.",
                        new Dictionary<string, string>
                        {
                            ["status"] = delivery.Status,
                            ["requiredStatus"] = DeliveryRequestStatuses.Packed
                        });
                }

                if (string.IsNullOrWhiteSpace(delivery.Carrier))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID,
                        "A carrier is required before a shipment can be dispatched.",
                        new Dictionary<string, string> { ["carrier"] = "Required." });
                }

                ValidateInstructionLength(delivery.ShippingInstructions, 2000, "shippingInstructions");
                ValidateInstructionLength(delivery.Carrier, 128, "carrier");
                ValidateInstructionLength(delivery.TrackingNumber, 128, "trackingNumber");
                ValidateInstructionLength(delivery.SpecialHandling, 500, "specialHandling");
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
                        ["legalEntityId"] = delivery.LegalEntityId.ToString()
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
                            ["reserved"] = deliverable.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["requested"] = requested.ToString("0.000000", CultureInfo.InvariantCulture)
                        });
                }
            }

            var remainingByReservation = reservationProjection.Active.ToDictionary(
                entry => entry.Key,
                entry => Amounts.RoundQuantity(entry.Value.RemainingQuantity));
            var movementLines = new List<StockMovementLine>();
            var movementSources = new List<Guid>();
            var shipPickLines = new List<PickTaskLine>();

            if (ship)
            {
                var completedPickTask = await database.PickTasks
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && x.DeliveryRequestId == deliveryRequestId
                        && x.Status == PickTaskStatuses.Completed)
                    .OrderByDescending(x => x.CompletedAt)
                    .ThenByDescending(x => x.CreatedAt)
                    .FirstOrDefaultAsync(cancellationToken);

                if (completedPickTask is null)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_PICK_TASK_NOT_COMPLETE,
                        "A completed pick task is required before the delivery can be shipped.",
                        new Dictionary<string, string> { ["deliveryRequestId"] = deliveryRequestId.ToString() });
                }

                shipPickLines = await database.PickTaskLines
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId && x.PickTaskId == completedPickTask.Id)
                    .OrderBy(x => x.LineNumber)
                    .ToListAsync(cancellationToken);
                var pickLinesByDeliveryLine = shipPickLines
                    .GroupBy(x => x.DeliveryRequestLineId)
                    .ToDictionary(group => group.Key, group => group.ToList());
                var deliveryLineIds = deliveryLines.Select(x => x.Id).ToHashSet();
                var coverageFields = new Dictionary<string, string>();

                if (shipPickLines.Any(x => !deliveryLineIds.Contains(x.DeliveryRequestLineId)))
                {
                    coverageFields["pickTaskId"] = completedPickTask.Id.ToString();
                }

                foreach (var line in deliveryLines)
                {
                    var requestedLine = Amounts.RoundQuantity(line.RequestedQuantity);
                    var pickLines = pickLinesByDeliveryLine.GetValueOrDefault(line.Id, []);
                    var taskQuantity = Amounts.RoundQuantity(pickLines.Sum(x => x.Quantity));
                    var pickedQuantity = Amounts.RoundQuantity(pickLines.Sum(x => x.PickedQuantity));

                    if (pickLines.Count == 0
                        || taskQuantity != requestedLine
                        || pickedQuantity != requestedLine
                        || pickLines.Any(x => Amounts.RoundQuantity(x.PickedQuantity) != Amounts.RoundQuantity(x.Quantity)))
                    {
                        coverageFields[line.Id.ToString()] = "Picked quantity does not match the delivery line quantity.";
                    }
                }

                if (coverageFields.Count > 0)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_PICK_TASK_NOT_COMPLETE,
                        "The completed pick task does not cover the delivery quantities.",
                        coverageFields);
                }

                foreach (var line in deliveryLines)
                {
                    foreach (var pickLine in shipPickLines
                        .Where(x => x.DeliveryRequestLineId == line.Id)
                        .OrderBy(x => x.LineNumber))
                    {
                        var need = Amounts.RoundQuantity(pickLine.PickedQuantity);

                        if (need <= 0)
                        {
                            continue;
                        }

                        var storageLocationId = pickLine.StorageLocationId ?? line.StorageLocationId;
                        var candidates = reservationsByLine.GetValueOrDefault(line.SalesOrderLineId, [])
                            .Where(reservation => reservation.ItemId == pickLine.ItemId
                                && reservation.WarehouseId == delivery.WarehouseId
                                && reservation.StorageLocationId == storageLocationId
                                && reservation.LotId == pickLine.LotId
                                && reservation.SerialId == pickLine.SerialId);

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
                                ItemId: pickLine.ItemId,
                                Quantity: take,
                                Uom: pickLine.Uom,
                                WarehouseId: delivery.WarehouseId,
                                StorageLocationId: storageLocationId,
                                LotId: pickLine.LotId,
                                SerialId: pickLine.SerialId,
                                ReservationId: reservation.ReservationId));
                            movementSources.Add(line.Id);
                            remainingByReservation[reservation.ReservationId] = Amounts.RoundQuantity(reservedLeft - take);
                            need = Amounts.RoundQuantity(need - take);
                        }

                        if (need > 0)
                        {
                            throw new Rejection(
                                RejectionCodes.SALES_DELIVERY_EXCEEDS_RESERVATION,
                                "The picked delivery line is not covered by open reservations on its picked stock key.",
                                new Dictionary<string, string>
                                {
                                    ["deliveryRequestLineId"] = line.Id.ToString(),
                                    ["uncovered"] = need.ToString("0.000000", CultureInfo.InvariantCulture)
                                });
                        }
                    }
                }
            }
            else
            {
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
                                ["uncovered"] = need.ToString("0.000000", CultureInfo.InvariantCulture)
                            });
                    }
                }
            }

            var movement = await movements.PostGoodsIssue(
                new StockMovementRequest(
                    $"sales-issue:{delivery.Id}",
                    delivery.LegalEntityId,
                    new DocumentReference("Sales", "delivery", delivery.Id)
                    {
                        DocumentNumber = delivery.DocumentNumber,
                        Version = delivery.Version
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
                        ["returnedLines"] = movement.Lines.Count.ToString(CultureInfo.InvariantCulture)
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
                            ["lineIndex"] = index.ToString(CultureInfo.InvariantCulture)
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
                            ["rejected"] = rejectedQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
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
                            ["accepted"] = deliveredQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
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
                cancellationToken,
                targetStatus);

            shipmentSync = await ShipmentWorkflow.SyncOnDeliveryPostAsync(
                database,
                numbering,
                tenantId,
                session.UserId,
                delivery,
                order,
                deliveryLines,
                movement.PostingId,
                movement.DocumentNumber,
                goodsIssueAt,
                confirmedEvent.GoodsIssueDate,
                now,
                correlationId,
                ship,
                cancellationToken);

            if (ship)
            {
                database.IdempotencyKeys.Add(new IdempotencyKey
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    Operation = ShipOperation,
                    Key = shipIdempotencyKey!,
                    ResourceId = delivery.Id,
                    CreatedAt = now
                });
            }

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

        if (shipmentSync is not null)
        {
            if (shipmentSync.Created)
            {
                await auditTrail.Append(
                    new AuditEntry(
                        "created",
                        "Shipment",
                        shipmentSync.Shipment.Id,
                        shipmentSync.Shipment.LegalEntityId,
                        null,
                        new
                        {
                            shipmentSync.Shipment.ShipmentNumber,
                            shipmentSync.Shipment.DeliveryRequestId,
                            shipmentSync.Shipment.Carrier,
                            shipmentSync.Shipment.TrackingNumber,
                            shipmentSync.Shipment.Status,
                            shipmentSync.Shipment.Version
                        }),
                    cancellationToken);
            }

            await auditTrail.Append(
                new AuditEntry(
                    "dispatched",
                    "Shipment",
                    shipmentSync.Shipment.Id,
                    shipmentSync.Shipment.LegalEntityId,
                    shipmentSync.Created
                        ? null
                        : new
                        {
                            status = ShipmentStatuses.Planned,
                            version = shipmentSync.Shipment.Version - 1
                        },
                    new
                    {
                        status = shipmentSync.Shipment.Status,
                        shipmentSync.Shipment.Version,
                        shipmentSync.Shipment.ShippedAt,
                        shipmentSync.Shipment.Carrier,
                        shipmentSync.Shipment.TrackingNumber
                    }),
                cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                ship ? "shipped" : "confirmed",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                new { status = delivery.Status, delivery.Version },
                new
                {
                    status = targetStatus,
                    version = delivery.Version + 1,
                    goodsIssueAt,
                    goodsIssueDate = confirmedEvent.GoodsIssueDate,
                    stockPostingId = confirmedEvent.StockPostingId,
                    invoiceId = outcome.Request.InvoiceId,
                    orderStatus = outcome.OrderStatus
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
                    deliveryRequestId = delivery.Id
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
        var finalProgress = await DeliveryFulfillmentQueries.ProgressAsync(
            database,
            tenantId,
            [deliveryRequestId],
            cancellationToken);

        context.SetVersionHeader(finalDelivery.Version);
        return Results.Ok(DeliveryRequestQueries.View(
            finalDelivery,
            finalLines,
            finalProgress.GetValueOrDefault(deliveryRequestId)));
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
        CancellationToken cancellationToken,
        string? targetStatus = null)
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
                        - line.CancelledQuantity))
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
            UpdatedAt = now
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
            Status = targetStatus ?? DeliveryRequestStatuses.Confirmed,
            ConfirmedAt = now,
            GoodsIssueAt = goodsIssueAt,
            GoodsIssueDate = goodsIssueDate,
            StockPostingId = stockPostingId,
            StockPostingNumber = stockPostingNumber,
            InvoiceDate = invoicePreparation.Request.InvoiceDate,
            UpdatedAt = now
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

    private static void ValidateInstructionLength(string? value, int maxLength, string field)
    {
        if (value is not null && value.Length > maxLength)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID,
                $"{field} must not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }
    }
}
