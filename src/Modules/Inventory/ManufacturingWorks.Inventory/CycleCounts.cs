using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static class CycleCounts
{
    internal const string CreateKind = "cycle_count";
    internal const string PostKind = "cycle_count_post";

    internal static async Task<IResult> Create(
        InventoryDbContext database,
        IItemCatalog items,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateCycleCountRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.AdjustManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = InventoryRequest.IdempotencyKey(request);
        var now = DateTimeOffset.UtcNow;

        InventoryFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        InventoryFormat.EnsureIdentifier(body.WarehouseId, "warehouseId");
        InventoryFormat.EnsureIdentifier(body.StorageLocationId, "storageLocationId");

        if (body.Lines is null || body.Lines.Count == 0)
        {
            throw new Rejection(
                "INVENTORY_POSTING_EMPTY",
                "A cycle count requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line is required." });
        }

        var existing = await InventoryPostingKeys.FindAsync(database, tenantId, CreateKind, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            return Results.Ok(await ViewAsync(database, tenantId, existing.PostingId, cancellationToken));
        }

        var countId = Guid.NewGuid();
        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "stock_adjustment", body.LegalEntityId),
            cancellationToken)).Value;

        var resolved = new List<CycleCountLine>(body.Lines.Count);
        var keys = new HashSet<StockKey>();

        foreach (var line in body.Lines)
        {
            var status = StockStatusTransitions.EnsureKnown(line.StockStatus);
            var snapshot = await items.Get(line.ItemId, cancellationToken);
            var counted = InventoryFormat.ParseQuantity(line.CountedQuantity, "countedQuantity");
            var quantity = await InventoryItems.BaseQuantityAsync(
                services.GetService<IUomConverter>(),
                snapshot,
                counted.Value,
                counted.Uom,
                cancellationToken);

            if (quantity < 0)
            {
                throw new Rejection(
                    "INVENTORY_QUANTITY_INVALID",
                    "A counted quantity cannot be negative.",
                    new Dictionary<string, string> { ["countedQuantity"] = quantity.ToString("0.000000") });
            }

            var key = new StockKey(line.ItemId, body.WarehouseId, body.StorageLocationId, line.LotId, line.SerialId, status);

            if (!keys.Add(key))
            {
                throw new Rejection(
                    "INVENTORY_CYCLE_COUNT_DUPLICATE_KEY",
                    "A cycle count may contain one line per stock key.",
                    new Dictionary<string, string> { ["itemId"] = line.ItemId.ToString() });
            }

            var projected = await database.StockBalances
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.ItemId == key.ItemId
                    && x.WarehouseId == key.WarehouseId
                    && x.StorageLocationId == key.StorageLocationId
                    && x.StockStatus == key.StockStatus
                    && x.LotId == key.LotId
                    && x.SerialId == key.SerialId)
                .Select(x => x.Quantity)
                .FirstOrDefaultAsync(cancellationToken);

            resolved.Add(new CycleCountLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CycleCountId = countId,
                ItemId = line.ItemId,
                LotId = line.LotId,
                SerialId = line.SerialId,
                StockStatus = status,
                ProjectedQuantity = projected,
                CountedQuantity = quantity,
                DifferenceQuantity = Valuation.RoundQuantity(quantity - projected),
                Uom = snapshot.BaseUom,
            });
        }

        var count = new CycleCount
        {
            Id = countId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Number = number,
            WarehouseId = body.WarehouseId,
            StorageLocationId = body.StorageLocationId,
            Status = "counted",
            CountedAt = (body.CountedAt ?? now).ToUniversalTime(),
            CreatedAt = now,
            Version = 1,
            ActorUserId = actorUserId,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = CreateKind,
            IdempotencyKey = idempotencyKey,
            PostingId = countId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            var actual = await InventoryPostingKeys.FindAsync(database, tenantId, CreateKind, idempotencyKey, cancellationToken)
                ?? throw new Rejection("INVENTORY_POSTING_REPLAY_FAILED", "The cycle count key exists without its document.");
            return Results.Ok(await ViewAsync(database, tenantId, actual.PostingId, cancellationToken));
        }

        database.CycleCounts.Add(count);
        database.CycleCountLines.AddRange(resolved);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await InventoryAudit.AppendAsync(
            services,
            new AuditEntry("counted", "CycleCount", countId, body.LegalEntityId, null, new { number, lines = resolved.Count }),
            cancellationToken);

        return Results.Created($"/api/v1/cycle-counts/{countId}", View(count, resolved));
    }

    internal static async Task<IResult> Post(
        Guid cycleCountId,
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IConfiguration configuration,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.AdjustManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = InventoryRequest.IdempotencyKey(http.Request);
        var now = DateTimeOffset.UtcNow;

        var count = await database.CycleCounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == cycleCountId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No cycle count matches the identifier.");

        var lines = await database.CycleCountLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CycleCountId == cycleCountId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var version = InventoryRequest.RequireVersion(http.Request, count.Version);
        var existing = await InventoryPostingKeys.FindAsync(database, tenantId, PostKind, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            await RetryAccountingAsync(database, legalEntities, services, tenantId, cycleCountId, cancellationToken);
            http.Response.Headers.ETag = version.ToString();
            return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
        }

        if (count.Status == "posted")
        {
            throw new Rejection(
                "INVENTORY_CONCURRENCY_CONFLICT",
                "The cycle count has already been posted.",
                new Dictionary<string, string> { ["cycleCountId"] = cycleCountId.ToString() });
        }

        var entity = await legalEntities.Get(count.LegalEntityId, cancellationToken);
        var threshold = InventorySettings.AdjustmentApprovalThreshold(configuration);
        var approvalHeld = session.Holds(InventoryPermissions.AdjustApprove);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = PostKind,
            IdempotencyKey = idempotencyKey,
            PostingId = cycleCountId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            await RetryAccountingAsync(database, legalEntities, services, tenantId, cycleCountId, cancellationToken);
            http.Response.Headers.ETag = version.ToString();
            return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
        }

        var postedLines = new List<CycleCountLine>(lines.Count);
        var outcomes = new List<AdjustmentOutcome>();

        foreach (var line in lines)
        {
            var key = new StockKey(
                line.ItemId,
                count.WarehouseId,
                count.StorageLocationId,
                line.LotId,
                line.SerialId,
                line.StockStatus);

            var current = await EnsureReconciledAsync(database, tenantId, count.LegalEntityId, key, cancellationToken);

            if (current != line.ProjectedQuantity)
            {
                throw new Rejection(
                    "INVENTORY_LEDGER_PROJECTION_MISMATCH",
                    "The projected quantity changed since the count was recorded.",
                    new Dictionary<string, string>
                    {
                        ["itemId"] = line.ItemId.ToString(),
                        ["recorded"] = line.ProjectedQuantity.ToString("0.000000"),
                        ["current"] = current.ToString("0.000000"),
                    });
            }

            if (line.DifferenceQuantity == 0)
            {
                postedLines.Add(line);
                continue;
            }

            var adjustmentId = Guid.NewGuid();
            var adjustmentNumber = (await numbering.Allocate(
                new DocumentNumberRequest("Inventory", "stock_adjustment", count.LegalEntityId),
                cancellationToken)).Value;

            var outcome = await AdjustmentPoster.PostAsync(
                database,
                new AdjustmentInstruction(
                    adjustmentId,
                    count.LegalEntityId,
                    line.ItemId,
                    count.WarehouseId,
                    count.StorageLocationId,
                    line.LotId,
                    line.SerialId,
                    line.StockStatus,
                    line.DifferenceQuantity,
                    line.Uom,
                    "cycle_count",
                    cycleCountId,
                    approvalHeld ? cycleCountId : null,
                    null,
                    $"cycle:{cycleCountId:N}:{line.Id:N}"),
                tenantId,
                actorUserId,
                correlationId,
                adjustmentNumber,
                now,
                approvalHeld,
                threshold,
                entity.BaseCurrency,
                cancellationToken);

            postedLines.Add(line with { AdjustmentId = outcome.Header.Id });
            outcomes.Add(outcome);
        }

        var accounting = outcomes.Any(x => x.Header.ValueDelta != 0)
            ? InventoryAccounting.Require(services)
            : null;

        var updated = count with
        {
            Status = "posted",
            PostedAt = now,
            Version = version + 1,
        };

        database.Entry(await database.CycleCounts.FirstAsync(x => x.Id == cycleCountId, cancellationToken))
            .CurrentValues.SetValues(updated);

        foreach (var line in postedLines.Where(x => x.AdjustmentId is not null))
        {
            database.Entry(await database.CycleCountLines.FirstAsync(x => x.Id == line.Id, cancellationToken))
                .CurrentValues.SetValues(line);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        foreach (var outcome in outcomes)
        {
            if (accounting is null)
            {
                await InventoryAccounting.MarkPostedAsync(database, outcome.Posting, outcome.Outbox, cancellationToken);
            }
            else
            {
                await AdjustmentAccounting.PostAsync(accounting, database, entity, outcome, cancellationToken);
            }
        }

        await InventoryAudit.AppendAsync(
            services,
            new AuditEntry(
                "posted",
                "CycleCount",
                cycleCountId,
                count.LegalEntityId,
                count,
                updated),
            cancellationToken);

        http.Response.Headers.ETag = updated.Version.ToString();

        return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);
        var tenantId = session.RequiredTenantId;
        var limit = InventoryRequest.Limit(request);
        var cursor = InventoryRequest.Cursor(request);

        var query = database.CycleCounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await InventoryPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? InventoryRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        var countIds = rows.Select(x => x.Id).ToList();
        var allLines = await database.CycleCountLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && countIds.Contains(x.CycleCountId))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var linesByCount = allLines
            .GroupBy(x => x.CycleCountId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CycleCountLine>)g.ToList());

        return Results.Ok(new PageView<CycleCountView>(
            rows.Select(count => View(count, linesByCount.GetValueOrDefault(count.Id) ?? [])).ToList(),
            page));
    }

    private static async Task<decimal> EnsureReconciledAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        CancellationToken cancellationToken)
    {
        var rows = await InventoryBalances.LockGroupAsync(
            database,
            tenantId,
            legalEntityId,
            key.ItemId,
            key.WarehouseId,
            key.LotId,
            cancellationToken);

        var balance = rows.FirstOrDefault(x =>
            x.StorageLocationId == key.StorageLocationId
            && x.SerialId == key.SerialId
            && x.StockStatus == key.StockStatus);

        var ledgerQuantity = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ItemId == key.ItemId
                && x.WarehouseId == key.WarehouseId
                && x.StorageLocationId == key.StorageLocationId
                && x.StockStatus == key.StockStatus
                && x.LotId == key.LotId
                && x.SerialId == key.SerialId)
            .Select(x => (decimal?)x.Quantity)
            .SumAsync(cancellationToken) ?? 0;

        var ledgerValue = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ItemId == key.ItemId
                && x.WarehouseId == key.WarehouseId
                && x.StorageLocationId == key.StorageLocationId
                && x.StockStatus == key.StockStatus
                && x.LotId == key.LotId
                && x.SerialId == key.SerialId)
            .Select(x => (decimal?)x.Value)
            .SumAsync(cancellationToken) ?? 0;

        if (balance is null)
        {
            if (ledgerQuantity != 0 || ledgerValue != 0)
            {
                throw Mismatch(key, ledgerQuantity, 0);
            }

            return 0;
        }

        if (Valuation.RoundQuantity(ledgerQuantity) != balance.Quantity || Valuation.RoundMoney(ledgerValue) != balance.Value)
        {
            throw Mismatch(key, ledgerQuantity, balance.Quantity);
        }

        return balance.Quantity;
    }

    private static Rejection Mismatch(StockKey key, decimal ledgerQuantity, decimal projectedQuantity) => new(
        "INVENTORY_LEDGER_PROJECTION_MISMATCH",
        "The balance projection does not match the stock ledger.",
        new Dictionary<string, string>
        {
            ["itemId"] = key.ItemId.ToString(),
            ["warehouseId"] = key.WarehouseId.ToString(),
            ["ledgerQuantity"] = ledgerQuantity.ToString("0.000000"),
            ["projectedQuantity"] = projectedQuantity.ToString("0.000000"),
        });

    private static async Task RetryAccountingAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        Guid tenantId,
        Guid cycleCountId,
        CancellationToken cancellationToken)
    {
        var adjustmentIds = await database.CycleCountLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CycleCountId == cycleCountId && x.AdjustmentId != null)
            .OrderBy(x => x.Id)
            .Select(x => x.AdjustmentId!.Value)
            .ToListAsync(cancellationToken);

        foreach (var adjustmentId in adjustmentIds)
        {
            await AdjustmentAccounting.RetryAsync(
                database,
                legalEntities,
                services,
                tenantId,
                adjustmentId,
                cancellationToken);
        }
    }

    private static async Task<CycleCountView> ViewAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid cycleCountId,
        CancellationToken cancellationToken)
    {
        var count = await database.CycleCounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == cycleCountId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No cycle count matches the identifier.");

        var lines = await database.CycleCountLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CycleCountId == cycleCountId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        return View(count, lines);
    }

    private static CycleCountView View(CycleCount count, IReadOnlyList<CycleCountLine> lines) => new(
        count.Id,
        count.Number,
        count.LegalEntityId,
        count.WarehouseId,
        count.StorageLocationId,
        count.Status == "posted" ? "closed" : "open",
        count.CountedAt,
        lines.Select(line => new CycleCountLineView(
            line.ItemId,
            line.LotId,
            line.SerialId,
            line.StockStatus,
            InventoryFormat.Quantity(line.ProjectedQuantity, line.Uom),
            InventoryFormat.Quantity(line.CountedQuantity, line.Uom),
            InventoryFormat.Quantity(line.DifferenceQuantity, line.Uom),
            line.AdjustmentId)).ToList(),
        count.Version);
}
