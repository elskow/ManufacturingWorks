using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal sealed record CreatePickTaskRequest(
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid ItemId,
    decimal Quantity,
    Guid? LotId);

internal sealed record PickTaskCompleteLineRequest(Guid LineId, decimal PickedQuantity);

internal sealed record PickTaskCompleteRequest(IReadOnlyList<PickTaskCompleteLineRequest>? Lines);

internal sealed record PickTaskCancelRequest(string? Reason);

internal static class PickTaskStatuses
{
    internal const string Open = "open";
    internal const string Completed = "completed";
    internal const string Cancelled = "cancelled";
}

internal static class PickTaskEndpoints
{
    internal static async Task<IResult> SuggestPutaway(
        Guid warehouseId,
        InventoryDbContext database,
        IWarehouseDirectory warehouseDirectory,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.StockRead, warehouseId, cancellationToken);

        var quantityText = request.Query["quantity"].ToString();
        var quantity = decimal.TryParse(quantityText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            ? Amounts.RoundQuantity(parsed)
            : 0m;

        if (quantity < 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "quantity must be zero or more.",
                "quantity",
                "Zero or more.");
        }

        var preferredText = request.Query["preferredLocationId"].ToString();
        var preferredLocationId = Guid.TryParse(preferredText, out var preferred) ? preferred : (Guid?)null;

        var locations = await warehouseDirectory.ListLocationsAsync(warehouseId, cancellationToken);
        var occupancy = await database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouseId
                && x.StockStatus != StockStatuses.Scrap)
            .GroupBy(x => x.StorageLocationId)
            .Select(group => new { LocationId = group.Key, Quantity = group.Sum(x => x.Quantity) })
            .ToListAsync(cancellationToken);
        var occupancyByLocation = occupancy.ToDictionary(x => x.LocationId, x => Amounts.RoundQuantity(x.Quantity));

        var candidates = locations
            .Where(x => x.IsActive)
            .Select(location => new PutawayCandidate(
                location.StorageLocationId,
                location.Code,
                location.Zone,
                location.PutawayPriority,
                occupancyByLocation.GetValueOrDefault(location.StorageLocationId),
                location.CapacityQuantity,
                location.IsDefault))
            .ToList();

        var ranked = DirectedWarehousePlanner.RankPutaway(candidates, quantity, preferredLocationId);

        return Results.Ok(new PutawaySuggestionView(
            warehouseId,
            ranked.Select(candidate => new PutawaySuggestionRowView(
                candidate.StorageLocationId,
                candidate.Code,
                candidate.Zone,
                candidate.PutawayPriority,
                candidate.CurrentQuantity,
                candidate.CapacityQuantity,
                candidate.IsDefault)).ToList()));
    }

    internal static async Task<IResult> Create(
        CreatePickTaskRequest request,
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IWarehouseDirectory warehouseDirectory,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A pick task requires a legal entity, warehouse, item, and quantity.");
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockPost,
            request.LegalEntityId,
            cancellationToken);

        var quantity = Amounts.RoundQuantity(request.Quantity);

        if (quantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A pick task quantity must be greater than zero.",
                "quantity",
                "Greater than zero.");
        }

        var catalog = await InventoryItems.SnapshotsAsync(items, tenantId, [request.ItemId], cancellationToken);
        var item = catalog.GetValueOrDefault(request.ItemId)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No item matches the identifier.");

        var rows = await AvailableRowsAsync(database, warehouseDirectory, tenantId, request.LegalEntityId, request.WarehouseId, request.ItemId, item, request.LotId, cancellationToken);
        var allocations = DirectedWarehousePlanner.Allocate(rows, quantity);
        var allocatedTotal = Amounts.RoundQuantity(allocations.Sum(x => x.Quantity));

        if (allocatedTotal < quantity)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE,
                "Available stock at the warehouse does not cover the pick quantity.",
                new Dictionary<string, string>
                {
                    ["available"] = allocatedTotal.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        var now = DateTimeOffset.UtcNow;
        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "pick_task", request.LegalEntityId),
            cancellationToken)).Value;

        var task = new PickTask
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Number = number,
            LegalEntityId = request.LegalEntityId,
            WarehouseId = request.WarehouseId,
            ItemId = request.ItemId,
            Quantity = quantity,
            Status = PickTaskStatuses.Open,
            CreatedByUserId = session.UserId,
            CreatedAt = now
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.PickTasks.Add(task);

        var lineNumber = 1;

        foreach (var allocation in allocations)
        {
            database.PickTaskLines.Add(new PickTaskLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PickTaskId = task.Id,
                LineNumber = lineNumber++,
                StorageLocationId = allocation.StorageLocationId,
                LotId = allocation.LotId,
                SerialId = allocation.SerialId,
                Quantity = allocation.Quantity
            });
        }

        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "pick_task.create",
                "PickTask",
                task.Id,
                task.LegalEntityId,
                null,
                new { task.Number, task.WarehouseId, task.ItemId, task.Quantity, lineCount = allocations.Count }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Results.Created(
            $"/api/v1/pick-tasks/{task.Id}",
            await ViewAsync(database, items, tenantId, task.Id, cancellationToken));
    }

    internal static async Task<IResult> Complete(
        Guid pickTaskId,
        PickTaskCompleteRequest request,
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IStockMovementPostings stockMovements,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var task = await database.PickTasks
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == pickTaskId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No pick task matches the identifier.");

        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockPost,
            task.LegalEntityId,
            cancellationToken);

        if (!string.Equals(task.Status, PickTaskStatuses.Open, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_PICK_TASK_NOT_OPEN,
                $"A pick task in status {task.Status} cannot be completed.",
                "status",
                task.Status);
        }

        var lines = await database.PickTaskLines
            .Where(x => x.TenantId == tenantId && x.PickTaskId == task.Id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
        var requested = (request?.Lines ?? [])
            .GroupBy(x => x.LineId)
            .ToDictionary(group => group.Key, group => group.Last().PickedQuantity);

        var movementLines = new List<StockMovementLine>();

        foreach (var line in lines)
        {
            var picked = requested.TryGetValue(line.Id, out var pickedQuantity)
                ? Amounts.RoundQuantity(pickedQuantity)
                : 0m;

            if (picked < 0 || picked > line.Quantity)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A picked quantity may not exceed the allocated quantity of its line.",
                    $"lines.{line.Id}",
                    $"0 to {line.Quantity:0.000000}.");
            }

            if (line.SerialId is not null && picked is not (0m or 1m))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A serial line is picked whole or not at all.",
                    $"lines.{line.Id}",
                    "0 or 1.");
            }

            database.Entry(line).CurrentValues.SetValues(line with { PickedQuantity = picked });

            if (picked > 0)
            {
                movementLines.Add(new StockMovementLine(
                    task.ItemId,
                    picked,
                    "",
                    task.WarehouseId,
                    line.StorageLocationId,
                    LotId: line.LotId,
                    SerialId: line.SerialId));
            }
        }

        if (movementLines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_POSTING_EMPTY,
                "A completed pick task needs at least one picked line.");
        }

        var catalog = await InventoryItems.SnapshotsAsync(items, tenantId, [task.ItemId], cancellationToken);
        var itemSnapshot = catalog.GetValueOrDefault(task.ItemId);
        var uom = itemSnapshot?.BaseUom ?? "";
        movementLines = movementLines
            .Select(line => line with { Uom = uom })
            .ToList();
        var now = DateTimeOffset.UtcNow;

        if (itemSnapshot is not null)
        {
            var lotIds = movementLines
                .Where(line => line.LotId is not null)
                .Select(line => line.LotId!.Value)
                .Distinct()
                .ToArray();
            var lots = lotIds.Length == 0
                ? new Dictionary<Guid, Lot>()
                : await database.Lots
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId && lotIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, cancellationToken);

            foreach (var line in movementLines)
            {
                if (line.LotId is { } lotId && lots.TryGetValue(lotId, out var lot))
                {
                    InventoryItems.EnsureLotNotExpired(itemSnapshot, lot, now);
                }
            }
        }

        var movement = await stockMovements.PostGoodsIssue(
            new StockMovementRequest(
                $"pick-task:{task.Id}",
                task.LegalEntityId,
                new DocumentReference("Inventory", "pick_task", task.Id),
                movementLines,
                task.Number),
            cancellationToken);

        var updated = task with
        {
            Status = PickTaskStatuses.Completed,
            StockPostingId = movement.PostingId,
            CompletedAt = now,
            Version = task.Version + 1
        };
        database.Entry(task).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "pick_task.complete",
                "PickTask",
                task.Id,
                task.LegalEntityId,
                new { status = task.Status },
                new { updated.Status, updated.StockPostingId, pickedLines = movementLines.Count }),
            cancellationToken);

        return Results.Ok(await ViewAsync(database, items, tenantId, task.Id, cancellationToken));
    }

    internal static async Task<IResult> Cancel(
        Guid pickTaskId,
        PickTaskCancelRequest request,
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var task = await database.PickTasks
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == pickTaskId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No pick task matches the identifier.");

        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockPost,
            task.LegalEntityId,
            cancellationToken);

        if (!string.Equals(task.Status, PickTaskStatuses.Open, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_PICK_TASK_NOT_OPEN,
                $"A pick task in status {task.Status} cannot be cancelled.",
                "status",
                task.Status);
        }

        var reason = (request?.Reason ?? "").Trim();

        if (reason.Length is 0 or > 512)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Cancelling a pick task requires a reason of at most 512 characters.",
                "reason",
                "Required, at most 512 characters.");
        }

        var updated = task with
        {
            Status = PickTaskStatuses.Cancelled,
            CancelReason = reason,
            Version = task.Version + 1
        };
        database.Entry(task).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "pick_task.cancel",
                "PickTask",
                task.Id,
                task.LegalEntityId,
                new { status = task.Status },
                new { updated.Status, updated.CancelReason }),
            cancellationToken);

        return Results.Ok(await ViewAsync(database, null, tenantId, task.Id, cancellationToken));
    }

    internal static async Task<IResult> Get(
        Guid pickTaskId,
        InventoryDbContext database,
        IItemCatalog items,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var task = await database.PickTasks
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == pickTaskId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No pick task matches the identifier.");

        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockRead,
            task.LegalEntityId,
            cancellationToken);

        return Results.Ok(await ViewAsync(database, items, tenantId, task.Id, cancellationToken));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        IItemCatalog items,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                "legalEntityId",
                "Required.");
        }

        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockRead,
            entityId,
            cancellationToken);

        var query = database.PickTasks
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entityId);

        var normalizedStatus = (status ?? "").Trim().ToLowerInvariant();

        if (normalizedStatus.Length > 0)
        {
            query = query.Where(x => x.Status == normalizedStatus);
        }

        var (rows, page) = await InventoryQueries.PageByIdAsync(
            query,
            request,
            cancellationToken);
        var views = new List<PickTaskView>(rows.Count);

        if (rows.Count > 0)
        {
            var taskIds = rows.Select(x => x.Id).ToArray();
            var lines = await database.PickTaskLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && taskIds.Contains(x.PickTaskId))
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);
            var linesByTask = lines
                .GroupBy(x => x.PickTaskId)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<PickTaskLine>)group.ToList());
            var catalog = await InventoryItems.SnapshotsAsync(
                items,
                tenantId,
                rows.Select(x => x.ItemId).Distinct(),
                cancellationToken);

            foreach (var row in rows)
            {
                var uom = catalog.GetValueOrDefault(row.ItemId)?.BaseUom ?? "";
                var taskLines = linesByTask.GetValueOrDefault(row.Id) ?? [];
                views.Add(MapView(row, taskLines, uom));
            }
        }

        return Results.Ok(new PageView<PickTaskView>(views, page));
    }

    private static async Task<IReadOnlyList<AvailableStockRow>> AvailableRowsAsync(
        InventoryDbContext database,
        IWarehouseDirectory warehouseDirectory,
        Guid tenantId,
        Guid legalEntityId,
        Guid warehouseId,
        Guid itemId,
        ItemSnapshot item,
        Guid? lotId,
        CancellationToken cancellationToken)
    {
        var balanceQuery = database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.WarehouseId == warehouseId
                && x.ItemId == itemId
                && x.Ownership == StockOwnership.Owned
                && x.StockStatus == StockStatuses.Available
                && x.Quantity - x.Reserved > 0);

        if (lotId is { } requiredLot)
        {
            balanceQuery = balanceQuery.Where(x => x.LotId == requiredLot);
        }

        var balances = await balanceQuery.ToListAsync(cancellationToken);

        var locations = await warehouseDirectory.ListLocationsAsync(warehouseId, cancellationToken);
        var locationById = locations.ToDictionary(x => x.StorageLocationId);
        var lotIds = balances.Where(x => x.LotId is not null).Select(x => x.LotId!.Value).Distinct().ToList();
        var lots = lotIds.Count == 0
            ? new Dictionary<Guid, Lot>()
            : await database.Lots
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && lotIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, cancellationToken);

        var now = DateTimeOffset.UtcNow;

        return balances
            .Where(balance => !item.Tracking.ExpiryRequired
                || (balance.LotId is { } availableLotId
                    && lots.TryGetValue(availableLotId, out var availableLot)
                    && !InventoryItems.IsExpiredLot(item, availableLot, now)))
            .Select(balance => new AvailableStockRow(
                balance.StorageLocationId,
                locationById.GetValueOrDefault(balance.StorageLocationId)?.Code ?? "",
                locationById.GetValueOrDefault(balance.StorageLocationId)?.PickPriority ?? 0,
                balance.LotId,
                balance.LotId is { } id && lots.TryGetValue(id, out var lot) ? lot.ExpiresAt : null,
                balance.SerialId,
                Amounts.RoundQuantity(balance.Quantity - balance.Reserved)))
            .ToList();
    }

    private static async Task<PickTaskView> ViewAsync(
        InventoryDbContext database,
        IItemCatalog? items,
        Guid tenantId,
        Guid pickTaskId,
        CancellationToken cancellationToken)
    {
        var task = await database.PickTasks
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == pickTaskId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No pick task matches the identifier.");
        var lines = await database.PickTaskLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PickTaskId == task.Id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
        var uom = "";

        if (items is not null)
        {
            var catalog = await InventoryItems.SnapshotsAsync(items, tenantId, [task.ItemId], cancellationToken);
            uom = catalog.GetValueOrDefault(task.ItemId)?.BaseUom ?? "";
        }

        return MapView(task, lines, uom);
    }

    private static PickTaskView MapView(
        PickTask task,
        IReadOnlyList<PickTaskLine> lines,
        string uom) => new(
            task.Id,
            task.Number,
            task.LegalEntityId,
            task.WarehouseId,
            task.ItemId,
            Format.Quantity(task.Quantity, uom),
            task.Status,
            task.StockPostingId,
            task.CancelReason,
            task.CreatedAt,
            task.CompletedAt,
            task.Version,
            lines.Select(line => new PickTaskLineView(
                line.Id,
                line.LineNumber,
                line.StorageLocationId,
                line.LotId,
                line.SerialId,
                Format.Quantity(line.Quantity, uom),
                line.PickedQuantity is { } picked ? Format.Quantity(picked, uom) : null)).ToList());
}
