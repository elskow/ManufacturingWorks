using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class PickTaskEndpoints
{
    private const string CreateOperation = "sales_pick_task_create";

    internal static async Task<IResult> List(
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? deliveryRequestId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(SalesPermissions.Read, entityId, cancellationToken);
        }
        else
        {
            session.Demand(SalesPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.PickTasks
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                SalesPermissions.Read,
                candidateEntityIds,
                cancellationToken);
            query = query.Where(x => allowedEntityIds.Contains(x.LegalEntityId));
        }

        if (deliveryRequestId is { } deliveryId)
        {
            query = query.Where(x => x.DeliveryRequestId == deliveryId);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (PickTaskStatuses.Open
                or PickTaskStatuses.InProgress
                or PickTaskStatuses.Completed
                or PickTaskStatuses.Cancelled))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a pick task status.",
                    new Dictionary<string, string> { ["status"] = "open, in_progress, completed, or cancelled." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var deliveryIds = rows.Select(x => x.DeliveryRequestId).Distinct().ToList();
        var deliveries = deliveryIds.Count == 0
            ? []
            : await database.DeliveryRequests
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && deliveryIds.Contains(x.Id))
                .ToListAsync(cancellationToken);
        var deliveryById = deliveries.ToDictionary(x => x.Id);
        var taskIds = rows.Select(x => x.Id).ToList();
        var lineRows = taskIds.Count == 0
            ? []
            : await database.PickTaskLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && taskIds.Contains(x.PickTaskId))
                .ToListAsync(cancellationToken);
        var linesByTask = lineRows.GroupBy(x => x.PickTaskId).ToDictionary(x => x.Key, x => x.ToList());
        var views = rows
            .Select(task => PickTaskQueries.View(
                task,
                deliveryById[task.DeliveryRequestId],
                linesByTask.GetValueOrDefault(task.Id, [])))
            .ToList();

        return Results.Ok(new PageView<PickTaskView>(
            views,
            Paging.Meta(rows, hasMore, x => x.Id)));
    }

    internal static async Task<IResult> Get(
        Guid pickTaskId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var task = await PickTaskQueries.FindAsync(database, session.RequiredTenantId, pickTaskId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No pick task matches the identifier.");

        await scopeAuthorizer.Demand(SalesPermissions.Read, task.LegalEntityId, cancellationToken);
        context.SetVersionHeader(task.Version);
        return Results.Ok(await PickTaskQueries.ViewAsync(database, session.RequiredTenantId, task, cancellationToken));
    }

    internal static async Task<IResult> Create(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IDocumentNumbering numbering,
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
        var idempotencyKey = request.IdempotencyKey();
        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == CreateOperation && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            var replayed = await PickTaskQueries.FindAsync(database, tenantId, replay.ResourceId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No pick task matches the identifier.");

            if (replayed.DeliveryRequestId != deliveryRequestId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key was used for another delivery request.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Use a new key for another delivery." });
            }

            await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, replayed.WarehouseId, cancellationToken);
            context.SetVersionHeader(replayed.Version);
            return Results.Ok(await PickTaskQueries.ViewAsync(database, tenantId, replayed, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, deliveryRequestId, cancellationToken);

        await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, delivery.WarehouseId, cancellationToken);
        request.RequireVersion(delivery.Version);

        if (delivery.StockPostingId is not null || DeliveryRequestStatuses.IsIssued(delivery.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_POSTED,
                "A posted delivery cannot open a pick task.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        if (delivery.Status != DeliveryRequestStatuses.Open)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot open a pick task.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var activeTask = await database.PickTasks
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.DeliveryRequestId == deliveryRequestId
                && (x.Status == PickTaskStatuses.Open || x.Status == PickTaskStatuses.InProgress))
            .Select(x => new { x.Id, x.Number })
            .FirstOrDefaultAsync(cancellationToken);

        if (activeTask is not null)
        {
            throw new Rejection(
                RejectionCodes.SALES_PICK_TASK_DUPLICATE,
                "An active pick task already exists for the delivery request.",
                new Dictionary<string, string>
                {
                    ["pickTaskId"] = activeTask.Id.ToString(),
                    ["number"] = activeTask.Number
                });
        }

        var deliveryLines = await DeliveryRequestQueries.LockLinesAsync(
            database,
            tenantId,
            deliveryRequestId,
            cancellationToken);

        if (deliveryLines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUANTITY_INVALID,
                "A delivery request requires lines before a pick task can be generated.",
                new Dictionary<string, string> { ["lines"] = "At least one open delivery line is required." });
        }

        var needs = new List<PickReservationNeed>(deliveryLines.Count);

        for (var index = 0; index < deliveryLines.Count; index++)
        {
            var line = deliveryLines[index];

            if (line.RequestedQuantity <= 0)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUANTITY_INVALID,
                    "Every delivery line requires a positive quantity.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity.value"] = "Greater than zero." });
            }

            needs.Add(new PickReservationNeed(
                line.Id,
                line.SalesOrderLineId,
                line.ItemId,
                delivery.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.SerialId,
                line.RequestedQuantity,
                $"lines[{index}]"));
        }

        var reservationCandidates = await PickTaskValidation.ReservationsByDeliveryLineAsync(
            database,
            reservations,
            tenantId,
            delivery,
            deliveryLines,
            cancellationToken);
        PickTaskValidation.EnsureReservationCoverage(reservationCandidates, needs);

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "pick_task", delivery.LegalEntityId),
            cancellationToken);
        var taskId = Guid.NewGuid();
        var locationIds = deliveryLines.Select(x => x.StorageLocationId).Distinct().ToList();
        var task = new PickTask
        {
            Id = taskId,
            TenantId = tenantId,
            Version = 1,
            Number = allocated.Value,
            LegalEntityId = delivery.LegalEntityId,
            DeliveryRequestId = delivery.Id,
            Status = PickTaskStatuses.Open,
            WarehouseId = delivery.WarehouseId,
            StorageLocationId = locationIds.Count == 1 ? locationIds[0] : null,
            CreatedBy = session.UserId,
            CreatedAt = now
        };
        var taskLines = deliveryLines
            .OrderBy(x => x.LineNumber)
            .Select((line, index) => new PickTaskLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PickTaskId = taskId,
                LineNumber = index + 1,
                DeliveryRequestLineId = line.Id,
                ItemId = line.ItemId,
                LotId = line.LotId,
                SerialId = line.SerialId,
                Quantity = Amounts.RoundQuantity(line.RequestedQuantity),
                Uom = line.Uom,
                PickedQuantity = 0,
                StorageLocationId = line.StorageLocationId,
                Status = PickTaskLineStatuses.Open
            })
            .ToList();

        database.PickTasks.Add(task);
        database.PickTaskLines.AddRange(taskLines);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = CreateOperation,
            Key = idempotencyKey,
            ResourceId = task.Id,
            CreatedAt = now
        });

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "PickTaskCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    pickTaskId = task.Id,
                    task.Number,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    delivery.SalesOrderId,
                    delivery.LegalEntityId,
                    task.WarehouseId,
                    task.StorageLocationId,
                    lines = taskLines.Select(line => new
                    {
                        lineId = line.Id,
                        deliveryRequestLineId = line.DeliveryRequestLineId,
                        line.ItemId,
                        line.LotId,
                        line.SerialId,
                        line.Quantity,
                        line.Uom,
                        line.StorageLocationId
                    })
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "PickTask",
                task.Id,
                task.LegalEntityId,
                null,
                new
                {
                    task.Number,
                    task.DeliveryRequestId,
                    task.WarehouseId,
                    lineCount = taskLines.Count
                }),
            cancellationToken);

        context.SetVersionHeader(task.Version);
        return Results.Created(
            $"/api/v1/sales/pick-tasks/{task.Id}",
            PickTaskQueries.View(task, delivery, taskLines));
    }

    internal static async Task<IResult> RecordPicks(
        Guid pickTaskId,
        RecordPicksRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IStockAvailabilityReader availability,
        IWarehouseDirectory warehouses,
        IItemCatalog items,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "At least one pick line quantity is required.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var task = await PickTaskQueries.LockAsync(database, tenantId, pickTaskId, cancellationToken);

        await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, task.WarehouseId, cancellationToken);
        request.RequireVersion(task.Version);

        if (!PickTaskStatuses.IsActive(task.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_PICK_TASK_TRANSITION_INVALID,
                $"A pick task in {task.Status} cannot record picks.",
                new Dictionary<string, string> { ["status"] = task.Status });
        }

        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, task.DeliveryRequestId, cancellationToken);

        if (delivery.StockPostingId is not null || DeliveryRequestStatuses.IsIssued(delivery.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_POSTED,
                "A posted delivery cannot record picks.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        if (delivery.Status != DeliveryRequestStatuses.Open)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot record picks.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var trackedLines = await PickTaskQueries.LockLinesAsync(database, tenantId, pickTaskId, cancellationToken);
        var taskLinesById = trackedLines.ToDictionary(x => x.Id);
        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            task.DeliveryRequestId,
            cancellationToken);
        var deliveryLinesById = deliveryLines.ToDictionary(x => x.Id);
        var finalLines = trackedLines.ToDictionary(x => x.Id);
        var fieldsByLine = new Dictionary<Guid, string>();
        var payloadLineIds = new HashSet<Guid>();
        var updatedLines = new List<PickTaskLine>(body.Lines.Count);
        var referencedItemIds = body.Lines
            .Select(payload => taskLinesById.TryGetValue(payload.LineId, out var line) ? line.ItemId : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        var itemsById = referencedItemIds.Length == 0
            ? new Dictionary<Guid, ItemSnapshot>()
            : (await items.GetMany(tenantId, referencedItemIds, cancellationToken)).ToDictionary(x => x.ItemId);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var payload = body.Lines[index];
            var field = $"lines[{index}]";

            if (payload.LineId == Guid.Empty || !payloadLineIds.Add(payload.LineId))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every payload line must reference a unique pick task line.",
                    new Dictionary<string, string> { [$"{field}.lineId"] = "A unique pick task line identifier is required." });
            }

            if (!taskLinesById.TryGetValue(payload.LineId, out var line))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The pick task line does not belong to this pick task.",
                    new Dictionary<string, string> { [$"{field}.lineId"] = payload.LineId.ToString() });
            }

            if (!deliveryLinesById.TryGetValue(line.DeliveryRequestLineId, out var deliveryLine))
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_ORDER_MISMATCH,
                    "The pick task line no longer matches a delivery line.",
                    new Dictionary<string, string> { [$"{field}.lineId"] = line.Id.ToString() });
            }

            var quantity = SalesFormat.ParseQuantity(payload.Quantity, line.Uom, $"{field}.quantity");
            var picked = Amounts.RoundQuantity(quantity.Value);
            var lineQuantity = Amounts.RoundQuantity(line.Quantity);

            if (picked > lineQuantity || picked > Amounts.RoundQuantity(deliveryLine.RequestedQuantity))
            {
                throw new Rejection(
                    RejectionCodes.SALES_PICK_QUANTITY_INVALID,
                    "A picked quantity cannot exceed the task line or delivery quantity.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity.value"] = lineQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["deliveryRequestLineId"] = deliveryLine.Id.ToString()
                    });
            }

            var locationId = payload.StorageLocationId ?? line.StorageLocationId ?? deliveryLine.StorageLocationId;
            var lotId = payload.LotId ?? line.LotId;
            var serialId = payload.SerialId ?? line.SerialId;
            var updated = line with
            {
                PickedQuantity = picked,
                StorageLocationId = locationId,
                LotId = lotId,
                SerialId = serialId,
                Status = picked == lineQuantity ? PickTaskLineStatuses.Picked : PickTaskLineStatuses.Open
            };
            finalLines[line.Id] = updated;
            fieldsByLine[line.Id] = field;
            updatedLines.Add(updated);

            if (!itemsById.TryGetValue(line.ItemId, out var item))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No item matches the identifier.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = line.ItemId.ToString() });
            }

            SalesItems.EnsureTracking(item, picked, lotId, serialId, field);
        }

        await PickTaskValidation.EnsureLocationsAsync(
            warehouses,
            task,
            updatedLines,
            fieldsByLine,
            cancellationToken);

        var finalTaskLines = finalLines.Values.OrderBy(x => x.LineNumber).ToList();
        var needs = new List<PickReservationNeed>();

        foreach (var line in finalTaskLines)
        {
            if (line.PickedQuantity <= 0)
            {
                continue;
            }

            if (!deliveryLinesById.TryGetValue(line.DeliveryRequestLineId, out var deliveryLine))
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_ORDER_MISMATCH,
                    "The pick task line no longer matches a delivery line.");
            }

            var locationId = line.StorageLocationId ?? deliveryLine.StorageLocationId;

            if (locationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.SALES_LOCATION_INVALID,
                    "A storage location is required to pick a line.");
            }

            needs.Add(new PickReservationNeed(
                line.DeliveryRequestLineId,
                deliveryLine.SalesOrderLineId,
                line.ItemId,
                task.WarehouseId,
                locationId,
                line.LotId,
                line.SerialId,
                line.PickedQuantity,
                fieldsByLine.GetValueOrDefault(line.Id, $"lines[{line.LineNumber - 1}]")));
        }

        var reservationCandidates = await PickTaskValidation.ReservationsByDeliveryLineAsync(
            database,
            reservations,
            tenantId,
            delivery,
            deliveryLines,
            cancellationToken);
        PickTaskValidation.EnsureReservationCoverage(reservationCandidates, needs);
        await PickTaskValidation.EnsureStockAvailabilityAsync(availability, task, finalTaskLines, cancellationToken);

        foreach (var tracked in trackedLines)
        {
            database.Entry(tracked).CurrentValues.SetValues(finalLines[tracked.Id]);
        }

        var updatedTask = task with
        {
            Status = PickTaskStatuses.InProgress,
            Version = task.Version + 1
        };

        database.Entry(task).CurrentValues.SetValues(updatedTask);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "picked",
                "PickTask",
                task.Id,
                task.LegalEntityId,
                null,
                new
                {
                    task.Number,
                    lines = payloadLineIds.Select(id => new
                    {
                        lineId = id,
                        pickedQuantity = finalLines[id].PickedQuantity,
                        finalLines[id].LotId,
                        finalLines[id].SerialId,
                        finalLines[id].StorageLocationId
                    })
                }),
            cancellationToken);

        context.SetVersionHeader(updatedTask.Version);
        return Results.Ok(PickTaskQueries.View(updatedTask, delivery, finalTaskLines));
    }

    internal static async Task<IResult> Complete(
        Guid pickTaskId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IStockAvailabilityReader availability,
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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var task = await PickTaskQueries.LockAsync(database, tenantId, pickTaskId, cancellationToken);

        await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, task.WarehouseId, cancellationToken);
        request.RequireVersion(task.Version);

        if (!PickTaskStatuses.IsActive(task.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_PICK_TASK_TRANSITION_INVALID,
                $"A pick task in {task.Status} cannot be completed.",
                new Dictionary<string, string> { ["status"] = task.Status });
        }

        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, task.DeliveryRequestId, cancellationToken);

        if (delivery.StockPostingId is not null || DeliveryRequestStatuses.IsIssued(delivery.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_POSTED,
                "A posted delivery cannot complete picking.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        if (delivery.Status != DeliveryRequestStatuses.Open)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot complete picking.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var taskLines = await PickTaskQueries.LockLinesAsync(database, tenantId, pickTaskId, cancellationToken);
        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            task.DeliveryRequestId,
            cancellationToken);
        var deliveryLinesById = deliveryLines.ToDictionary(x => x.Id);
        var incompleteFields = new Dictionary<string, string>();

        foreach (var line in taskLines.OrderBy(x => x.LineNumber))
        {
            var required = Amounts.RoundQuantity(line.Quantity);
            var picked = Amounts.RoundQuantity(line.PickedQuantity);

            if (required <= 0 || picked < required)
            {
                incompleteFields[$"lines[{line.LineNumber - 1}].pickedQuantity"] =
                    $"{picked.ToString("0.000000", CultureInfo.InvariantCulture)} of {required.ToString("0.000000", CultureInfo.InvariantCulture)}";
            }
        }

        if (incompleteFields.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_PICK_TASK_NOT_COMPLETE,
                "Every pick task line must be fully picked before completion.",
                incompleteFields);
        }

        var taskQuantitiesByDeliveryLine = taskLines
            .GroupBy(x => x.DeliveryRequestLineId)
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.Quantity)));

        foreach (var line in taskLines)
        {
            if (!deliveryLinesById.TryGetValue(line.DeliveryRequestLineId, out var deliveryLine))
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_ORDER_MISMATCH,
                    "The pick task line no longer matches a delivery line.");
            }

            if (Amounts.RoundQuantity(line.Quantity) > Amounts.RoundQuantity(deliveryLine.RequestedQuantity))
            {
                throw new Rejection(
                    RejectionCodes.SALES_PICK_QUANTITY_INVALID,
                    "A pick task quantity cannot exceed the delivery line quantity.",
                    new Dictionary<string, string>
                    {
                        ["deliveryRequestLineId"] = deliveryLine.Id.ToString(),
                        ["quantity"] = Amounts.RoundQuantity(deliveryLine.RequestedQuantity).ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }
        }

        var effectiveLines = taskLines
            .Select(line => line.StorageLocationId is null || line.StorageLocationId == Guid.Empty
                ? line with { StorageLocationId = deliveryLinesById[line.DeliveryRequestLineId].StorageLocationId }
                : line)
            .ToList();

        var uncovered = deliveryLines
            .Where(line => !taskQuantitiesByDeliveryLine.TryGetValue(line.Id, out var quantity)
                || quantity != Amounts.RoundQuantity(line.RequestedQuantity))
            .Select(line => line.Id)
            .ToList();

        if (uncovered.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_PICK_TASK_NOT_COMPLETE,
                "The pick task does not cover the full quantity of every delivery line.",
                uncovered.ToDictionary(id => $"deliveryRequestLineId.{id}", _ => "Pick task coverage differs from the delivery quantity."));
        }

        var needs = new List<PickReservationNeed>();

        foreach (var line in effectiveLines)
        {
            var deliveryLine = deliveryLinesById[line.DeliveryRequestLineId];
            var locationId = line.StorageLocationId ?? deliveryLine.StorageLocationId;

            if (locationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.SALES_LOCATION_INVALID,
                    "A storage location is required to complete picking.");
            }

            needs.Add(new PickReservationNeed(
                line.DeliveryRequestLineId,
                deliveryLine.SalesOrderLineId,
                line.ItemId,
                task.WarehouseId,
                locationId,
                line.LotId,
                line.SerialId,
                line.PickedQuantity,
                $"lines[{line.LineNumber - 1}]"));
        }

        var reservationCandidates = await PickTaskValidation.ReservationsByDeliveryLineAsync(
            database,
            reservations,
            tenantId,
            delivery,
            deliveryLines,
            cancellationToken);
        PickTaskValidation.EnsureReservationCoverage(reservationCandidates, needs);
        await PickTaskValidation.EnsureStockAvailabilityAsync(availability, task, effectiveLines, cancellationToken);

        foreach (var tracked in taskLines)
        {
            var effective = effectiveLines.First(line => line.Id == tracked.Id);

            if (!Equals(tracked, effective))
            {
                database.Entry(tracked).CurrentValues.SetValues(effective);
            }
        }

        var updatedTask = task with
        {
            Status = PickTaskStatuses.Completed,
            CompletedAt = now,
            Version = task.Version + 1
        };
        var updatedDelivery = delivery with
        {
            Status = DeliveryRequestStatuses.PackedReady,
            Version = delivery.Version + 1,
            UpdatedAt = now
        };

        database.Entry(task).CurrentValues.SetValues(updatedTask);
        database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "PickCompleted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    pickTaskId = task.Id,
                    task.Number,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    delivery.SalesOrderId,
                    delivery.LegalEntityId,
                    task.WarehouseId,
                    deliveryStatus = updatedDelivery.Status,
                    lines = effectiveLines.Select(line => new
                    {
                        lineId = line.Id,
                        deliveryRequestLineId = line.DeliveryRequestLineId,
                        line.ItemId,
                        line.LotId,
                        line.SerialId,
                        line.PickedQuantity,
                        line.Quantity,
                        line.Uom,
                        line.StorageLocationId
                    })
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "completed",
                "PickTask",
                task.Id,
                task.LegalEntityId,
                null,
                new
                {
                    task.Number,
                    task.DeliveryRequestId,
                    deliveryStatus = updatedDelivery.Status
                }),
            cancellationToken);

        context.SetVersionHeader(updatedTask.Version);
        return Results.Ok(PickTaskQueries.View(updatedTask, updatedDelivery, effectiveLines));
    }

    internal static async Task<IResult> Cancel(
        Guid pickTaskId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var body = await SalesRequest.OptionalBodyAsync<CancelPickTaskRequest>(request, cancellationToken);
        var reason = Format.Text(body?.Reason, "reason", 500, false);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var task = await PickTaskQueries.LockAsync(database, tenantId, pickTaskId, cancellationToken);

        await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, task.WarehouseId, cancellationToken);
        request.RequireVersion(task.Version);

        if (task.Status == PickTaskStatuses.Cancelled)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(task.Version);
            return Results.Ok(await PickTaskQueries.ViewAsync(database, tenantId, task, cancellationToken));
        }

        if (!PickTaskStatuses.IsActive(task.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_PICK_TASK_TRANSITION_INVALID,
                $"A pick task in {task.Status} cannot be cancelled.",
                new Dictionary<string, string> { ["status"] = task.Status });
        }

        var updated = task with
        {
            Status = PickTaskStatuses.Cancelled,
            Version = task.Version + 1
        };

        database.Entry(task).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "PickTask",
                task.Id,
                task.LegalEntityId,
                null,
                new
                {
                    task.Number,
                    task.DeliveryRequestId,
                    reason = string.IsNullOrEmpty(reason) ? null : reason
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PickTaskQueries.ViewAsync(database, tenantId, updated, cancellationToken));
    }
}
