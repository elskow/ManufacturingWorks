using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static class StockStatusTransitions
{
    internal static readonly string[] KnownStatuses =
    [
        StockStatuses.Available,
        StockStatuses.QualityHold,
        StockStatuses.Blocked,
        StockStatuses.InTransit,
        StockStatuses.Scrap,
    ];

    internal static string EnsureKnown(string? status)
    {
        var normalized = (status ?? "").Trim().ToLowerInvariant();

        if (!KnownStatuses.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                "INVENTORY_STOCK_STATUS_INVALID",
                "The stock status is not one of the inventory statuses.",
                new Dictionary<string, string> { ["stockStatus"] = normalized });
        }

        return normalized;
    }

    internal static void EnsureAllowed(string from, string to)
    {
        var allowed = (from, to) switch
        {
            (StockStatuses.Available, StockStatuses.QualityHold) => true,
            (StockStatuses.Available, StockStatuses.Blocked) => true,
            (StockStatuses.Available, StockStatuses.Scrap) => true,
            (StockStatuses.QualityHold, StockStatuses.Available) => true,
            (StockStatuses.QualityHold, StockStatuses.Blocked) => true,
            (StockStatuses.QualityHold, StockStatuses.Scrap) => true,
            (StockStatuses.Blocked, StockStatuses.Available) => true,
            (StockStatuses.Blocked, StockStatuses.Scrap) => true,
            (StockStatuses.InTransit, StockStatuses.Available) => true,
            _ => false,
        };

        if (!allowed)
        {
            throw new Rejection(
                "INVENTORY_STATUS_TRANSITION_INVALID",
                $"The transition from {from} to {to} is not permitted.",
                new Dictionary<string, string> { ["from"] = from, ["to"] = to });
        }
    }
}

public sealed class StockStatusApplier(
    InventoryDbContext database,
    IItemCatalog items,
    ILegalEntityDirectory legalEntities,
    IHttpContextAccessor httpContextAccessor,
    IServiceProvider services) : IStockStatusApplier
{
    internal const string Kind = "stock_disposition";

    internal sealed record DispositionResult(StockDisposition Header, List<StockDispositionLine> Lines, string Currency);

    public async Task ApplyDisposition(DispositionRequest request, CancellationToken cancellationToken)
    {
        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        if (request.InspectionId == Guid.Empty)
        {
            throw new Rejection(
                "INVENTORY_DISPOSITION_REFERENCE_REQUIRED",
                "A disposition requires an inspection reference.",
                new Dictionary<string, string> { ["inspectionId"] = "Required." });
        }

        var reference = request.InspectionId.ToString();

        await ApplyCoreAsync(
            tenantId,
            actorUserId,
            correlationId,
            request.LegalEntityId,
            request.InspectionId,
            request.NonconformanceId,
            reference,
            request.Lines,
            request.IdempotencyKey,
            cancellationToken);
    }

    internal async Task<DispositionResult> ApplyCoreAsync(
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        Guid legalEntityId,
        Guid? inspectionId,
        Guid? nonconformanceId,
        string reference,
        IReadOnlyList<DispositionLine> lines,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "An idempotency key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["IdempotencyKey"] = "Required, at most 200 characters." });
        }

        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 64)
        {
            throw new Rejection(
                "INVENTORY_DISPOSITION_REFERENCE_REQUIRED",
                "A disposition reference is required and may not exceed 64 characters.",
                new Dictionary<string, string> { ["dispositionRef"] = "Required, at most 64 characters." });
        }

        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (lines is null || lines.Count == 0)
        {
            throw new Rejection(
                "INVENTORY_POSTING_EMPTY",
                "A disposition requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line is required." });
        }

        var replay = await LoadByKeyAsync(tenantId, idempotencyKey, cancellationToken);

        if (replay is not null)
        {
            return replay;
        }

        var entity = await legalEntities.Get(legalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        var dispositionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var snapshots = await InventoryItems.SnapshotsAsync(items, lines.Select(x => x.ItemId), cancellationToken);
        var lots = await InventoryItems.LotsAsync(database, tenantId, lines.Select(x => x.LotId), cancellationToken);
        var serials = await InventoryItems.SerialsAsync(database, tenantId, lines.Select(x => x.SerialId), cancellationToken);

        var resolved = new List<ResolvedDispositionLine>(lines.Count);

        foreach (var line in lines)
        {
            InventoryFormat.EnsureIdentifier(line.ItemId, "itemId");
            InventoryFormat.EnsureIdentifier(line.WarehouseId, "warehouseId");
            InventoryFormat.EnsureIdentifier(line.StorageLocationId, "storageLocationId");

            var item = snapshots[line.ItemId];
            var target = StockStatusTransitions.EnsureKnown(line.TargetStatus);

            if (target is not (StockStatuses.Available or StockStatuses.Blocked or StockStatuses.Scrap))
            {
                throw new Rejection(
                    "INVENTORY_STATUS_TRANSITION_INVALID",
                    "A disposition releases quality-held stock to available, blocked, or scrap.",
                    new Dictionary<string, string> { ["targetStatus"] = target });
            }

            StockStatusTransitions.EnsureAllowed(StockStatuses.QualityHold, target);

            var quantity = await InventoryItems.BaseQuantityAsync(
                services.GetService<IUomConverter>(),
                item,
                line.Quantity,
                line.Uom,
                cancellationToken);

            if (quantity <= 0)
            {
                throw new Rejection(
                    "INVENTORY_QUANTITY_INVALID",
                    "A disposition line requires a positive quantity.",
                    new Dictionary<string, string> { ["quantity"] = quantity.ToString() });
            }

            if (item.Tracking.LotTracked && line.LotId is null)
            {
                throw new Rejection(
                    "INVENTORY_LOT_REQUIRED",
                    $"The item {item.Code} requires a lot.",
                    new Dictionary<string, string> { ["lotId"] = "Required for a lot-tracked item." });
            }

            if (item.Tracking.SerialTracked && line.SerialId is null)
            {
                throw new Rejection(
                    "INVENTORY_SERIAL_REQUIRED",
                    $"The item {item.Code} requires a serial number.",
                    new Dictionary<string, string> { ["serialId"] = "Required for a serial-tracked item." });
            }

            if (item.Tracking.SerialTracked && quantity != 1m)
            {
                throw new Rejection(
                    "INVENTORY_SERIAL_QUANTITY_INVALID",
                    "A serial-tracked line carries a quantity of exactly one.",
                    new Dictionary<string, string> { ["quantity"] = quantity.ToString("0.000000") });
            }

            var lot = line.LotId is { } lotId ? lots.GetValueOrDefault(lotId) : null;
            var serial = line.SerialId is { } serialId ? serials.GetValueOrDefault(serialId) : null;

            if (line.LotId is not null && lot is null)
            {
                throw new Rejection("INVENTORY_LOT_NOT_FOUND", "No lot matches the identifier.");
            }

            if (line.SerialId is not null && serial is null)
            {
                throw new Rejection("INVENTORY_SERIAL_NOT_FOUND", "No serial number matches the identifier.");
            }

            if (lot is not null && lot.ItemId != line.ItemId)
            {
                throw new Rejection("INVENTORY_LOT_ITEM_MISMATCH", "The lot belongs to another item.");
            }

            if (serial is not null && serial.ItemId != line.ItemId)
            {
                throw new Rejection("INVENTORY_SERIAL_ITEM_MISMATCH", "The serial number belongs to another item.");
            }

            resolved.Add(new ResolvedDispositionLine(
                line.ItemId,
                line.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.SerialId,
                quantity,
                item.BaseUom,
                target));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = Kind,
            IdempotencyKey = idempotencyKey,
            PostingId = dispositionId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);

            return await LoadByKeyAsync(tenantId, idempotencyKey, cancellationToken)
                ?? throw new Rejection("INVENTORY_POSTING_REPLAY_FAILED", "The disposition key exists without its disposition.");
        }

        var postingId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var entries = new List<StockLedgerEntry>(resolved.Count * 2);
        var linesOut = new List<StockDispositionLine>(resolved.Count);

        foreach (var group in resolved
                     .GroupBy(x => new { x.ItemId, x.WarehouseId, x.LotId })
                     .OrderBy(x => x.Key.ItemId)
                     .ThenBy(x => x.Key.WarehouseId)
                     .ThenBy(x => x.Key.LotId?.ToString("N") ?? ""))
        {
            var sourceKeys = group
                .Select(x => new StockKey(x.ItemId, x.WarehouseId, x.StorageLocationId, x.LotId, x.SerialId, StockStatuses.QualityHold))
                .Distinct()
                .ToList();

            var targetKeys = group
                .Select(x => new StockKey(x.ItemId, x.WarehouseId, x.StorageLocationId, x.LotId, x.SerialId, x.TargetStatus))
                .Distinct()
                .ToList();

            foreach (var key in sourceKeys.Concat(targetKeys).OrderBy(x => x.Order))
            {
                await InventoryBalances.UpsertAsync(database, tenantId, legalEntityId, key, cancellationToken);
            }

            var rows = await InventoryBalances.LockGroupAsync(
                database,
                tenantId,
                legalEntityId,
                group.Key.ItemId,
                group.Key.WarehouseId,
                group.Key.LotId,
                cancellationToken);

            foreach (var line in group)
            {
                var sourceKey = new StockKey(line.ItemId, line.WarehouseId, line.StorageLocationId, line.LotId, line.SerialId, StockStatuses.QualityHold);
                var targetKey = new StockKey(line.ItemId, line.WarehouseId, line.StorageLocationId, line.LotId, line.SerialId, line.TargetStatus);
                var source = InventoryBalances.Find(rows, sourceKey);
                var target = InventoryBalances.Find(rows, targetKey);

                if (source.Quantity < line.Quantity)
                {
                    throw new Rejection(
                        "INVENTORY_INSUFFICIENT_ON_HAND",
                        "The disposition exceeds the quality-held quantity.",
                        new Dictionary<string, string>
                        {
                            ["held"] = source.Quantity.ToString("0.000000"),
                            ["requested"] = line.Quantity.ToString("0.000000"),
                        });
                }

                var unitCost = Valuation.CurrentUnitCost(rows);
                var value = Valuation.IssueValue(line.Quantity, unitCost);
                var updatedSource = source with
                {
                    Quantity = Valuation.RoundQuantity(source.Quantity - line.Quantity),
                    Value = Math.Max(0, Valuation.RoundMoney(source.Value - value)),
                    AverageCost = source.Quantity == line.Quantity ? 0 : unitCost,
                    Version = source.Version + 1,
                };

                var updatedTarget = target with
                {
                    Quantity = Valuation.RoundQuantity(target.Quantity + line.Quantity),
                    Value = Valuation.RoundMoney(target.Value + value),
                    AverageCost = unitCost,
                    Version = target.Version + 1,
                };

                InventoryBalances.Set(database, source, updatedSource);
                InventoryBalances.Set(database, target, updatedTarget);
                Replace(rows, updatedSource);
                Replace(rows, updatedTarget);

                entries.Add(Entry(tenantId, legalEntityId, postingId, dispositionId, reference, line,
                    StockStatuses.QualityHold, -line.Quantity, unitCost, -value, entity.BaseCurrency,
                    actorUserId, eventId, correlationId, now));
                entries.Add(Entry(tenantId, legalEntityId, postingId, dispositionId, reference, line,
                    line.TargetStatus, line.Quantity, unitCost, value, entity.BaseCurrency,
                    actorUserId, eventId, correlationId, now));

                linesOut.Add(new StockDispositionLine
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    DispositionId = dispositionId,
                    ItemId = line.ItemId,
                    WarehouseId = line.WarehouseId,
                    StorageLocationId = line.StorageLocationId,
                    LotId = line.LotId,
                    SerialId = line.SerialId,
                    Quantity = line.Quantity,
                    Uom = line.Uom,
                    PriorStatus = StockStatuses.QualityHold,
                    NewStatus = line.TargetStatus,
                    PostingId = postingId,
                });
            }
        }

        var header = new StockDisposition
        {
            Id = dispositionId,
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            InspectionId = inspectionId,
            NonconformanceId = nonconformanceId,
            Reference = reference,
            PostedAt = now,
            ActorUserId = actorUserId,
            EventId = eventId,
            CorrelationId = correlationId,
        };

        database.StockDispositions.Add(header);
        database.StockDispositionLines.AddRange(linesOut);
        database.StockLedgerEntries.AddRange(entries);
        database.StockPostings.Add(new StockPosting
        {
            Id = postingId,
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            Kind = "stock_disposition",
            DocumentNumber = reference,
            SourceModule = "Quality",
            SourceType = "inspection",
            SourceId = inspectionId ?? dispositionId,
            TotalValue = entries.Where(x => x.Quantity > 0).Sum(x => x.Value),
            Currency = entity.BaseCurrency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = idempotencyKey,
        });

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "StockStatusChanged",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId,
                    dispositionId,
                    inspectionId,
                    nonconformanceId,
                    reference,
                    lines = linesOut.Select(x => new
                    {
                        x.ItemId,
                        x.WarehouseId,
                        x.StorageLocationId,
                        x.LotId,
                        x.SerialId,
                        x.Quantity,
                        x.PriorStatus,
                        x.NewStatus,
                    }),
                    occurredAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await InventoryAudit.AppendAsync(
            services,
            new AuditEntry(
                "status-changed",
                "StockDisposition",
                dispositionId,
                legalEntityId,
                null,
                new { reference, lines = linesOut.Count }),
            cancellationToken);

        return new DispositionResult(header, linesOut, entity.BaseCurrency);
    }

    internal async Task<DispositionResult?> LoadByKeyAsync(
        Guid tenantId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var key = await InventoryPostingKeys.FindAsync(database, tenantId, Kind, idempotencyKey, cancellationToken);

        if (key is null)
        {
            return null;
        }

        return await LoadAsync(database, legalEntities, tenantId, key.PostingId, cancellationToken);
    }

    internal static async Task<DispositionResult> LoadAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid dispositionId,
        CancellationToken cancellationToken)
    {
        var header = await database.StockDispositions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == dispositionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No stock disposition matches the identifier.");

        var lines = await database.StockDispositionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DispositionId == dispositionId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var entity = await legalEntities.Get(header.LegalEntityId, cancellationToken);

        return new DispositionResult(header, lines, entity.BaseCurrency);
    }

    internal static StockDispositionView View(DispositionResult result) =>
        View(result, result.Lines[0]);

    private static StockDispositionView View(DispositionResult result, StockDispositionLine line) => new(
        result.Header.Id,
        result.Header.LegalEntityId,
        line.ItemId,
        line.WarehouseId,
        line.StorageLocationId,
        line.LotId,
        line.SerialId,
        InventoryFormat.Quantity(line.Quantity, line.Uom),
        line.PriorStatus,
        line.NewStatus,
        result.Header.Reference,
        result.Header.PostedAt,
        result.Header.ActorUserId,
        result.Header.EventId);

    private static void Replace(List<StockBalance> rows, StockBalance balance)
    {
        var index = rows.FindIndex(x => x.Id == balance.Id);

        if (index >= 0)
        {
            rows[index] = balance;
        }
    }

    private static StockLedgerEntry Entry(
        Guid tenantId,
        Guid legalEntityId,
        Guid postingId,
        Guid dispositionId,
        string reference,
        ResolvedDispositionLine line,
        string status,
        decimal quantity,
        decimal unitCost,
        decimal value,
        string currency,
        Guid actorUserId,
        Guid eventId,
        string correlationId,
        DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        LegalEntityId = legalEntityId,
        PostingId = postingId,
        ItemId = line.ItemId,
        WarehouseId = line.WarehouseId,
        StorageLocationId = line.StorageLocationId,
        LotId = line.LotId,
        SerialId = line.SerialId,
        StockStatus = status,
        Quantity = quantity,
        UnitCost = unitCost,
        Value = value,
        Currency = currency,
        SourceModule = "Quality",
        SourceType = "inspection",
        SourceId = dispositionId,
        DocumentNumber = reference,
        ActorUserId = actorUserId,
        EventId = eventId,
        CorrelationId = correlationId,
        PostedAt = now,
    };

    private sealed record ResolvedDispositionLine(
        Guid ItemId,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        decimal Quantity,
        string Uom,
        string TargetStatus);
}

internal static class StockDispositionsEndpoint
{
    internal static async Task<IResult> Create(
        StockStatusApplier applier,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockDispositionRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockPost);
        var idempotencyKey = InventoryRequest.IdempotencyKey(request);
        var reference = (body.DispositionRef ?? "").Trim();
        var quantity = InventoryFormat.ParseQuantity(body.Quantity, "quantity");

        var replay = await applier.LoadByKeyAsync(session.RequiredTenantId, idempotencyKey, cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(StockStatusApplier.View(replay));
        }

        var result = await applier.ApplyCoreAsync(
            session.RequiredTenantId,
            session.UserId,
            InventoryRequestContext.CorrelationId(httpContextAccessor),
            body.LegalEntityId,
            null,
            null,
            reference,
            [
                new DispositionLine(
                    body.ItemId,
                    body.WarehouseId,
                    body.StorageLocationId,
                    quantity.Value,
                    quantity.Uom,
                    body.TargetStatus ?? "",
                    body.LotId,
                    body.SerialId),
            ],
            idempotencyKey,
            cancellationToken);

        return Results.Created($"/api/v1/stock-dispositions/{result.Header.Id}", StockStatusApplier.View(result));
    }
}
