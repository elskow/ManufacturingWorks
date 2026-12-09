using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal sealed record AdjustmentInstruction(
    Guid AdjustmentId,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    decimal QuantityDelta,
    string Uom,
    string ReasonCode,
    Guid? EvidenceAttachmentId,
    Guid? ApprovalInstanceId,
    Guid? ReversalOfEntryId,
    string IdempotencyKey);

internal sealed record AdjustmentOutcome(
    StockAdjustment Header,
    StockAdjustmentLine Line,
    StockPosting Posting,
    OutboxMessage Outbox);

internal static class AdjustmentPoster
{
    internal static async Task<AdjustmentOutcome> PostAsync(
        InventoryDbContext database,
        AdjustmentInstruction instruction,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        string number,
        DateTimeOffset now,
        bool approvalHeld,
        decimal approvalThreshold,
        string currency,
        CancellationToken cancellationToken)
    {
        if (instruction.QuantityDelta == 0)
        {
            throw new Rejection(
                "INVENTORY_ADJUSTMENT_EMPTY",
                "An adjustment requires a non-zero quantity delta.",
                new Dictionary<string, string> { ["quantityDelta"] = "Non-zero." });
        }

        if (instruction.ReversalOfEntryId is { } reversalOf)
        {
            var original = await database.StockLedgerEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.LegalEntityId == instruction.LegalEntityId && x.Id == reversalOf,
                    cancellationToken)
                ?? throw new Rejection(
                    "INVENTORY_REVERSAL_SOURCE_REQUIRED",
                    "The referenced ledger entry does not exist in this legal entity.",
                    new Dictionary<string, string> { ["reversalOf"] = reversalOf.ToString() });
        }

        var key = new StockKey(
            instruction.ItemId,
            instruction.WarehouseId,
            instruction.StorageLocationId,
            instruction.LotId,
            instruction.SerialId,
            instruction.StockStatus);

        await InventoryBalances.UpsertAsync(database, tenantId, instruction.LegalEntityId, key, cancellationToken);

        var rows = await InventoryBalances.LockGroupAsync(
            database,
            tenantId,
            instruction.LegalEntityId,
            instruction.ItemId,
            instruction.WarehouseId,
            instruction.LotId,
            cancellationToken);

        var balance = InventoryBalances.Find(rows, key);
        var priorQuantity = Valuation.BasisQuantity(rows);
        var priorValue = Valuation.BasisValue(rows);
        var unitCost = priorQuantity == 0 ? 0 : Valuation.UnitCost(priorQuantity, priorValue);
        var quantity = Math.Abs(instruction.QuantityDelta);
        var valueDelta = instruction.QuantityDelta > 0
            ? Valuation.ReceiptValue(quantity, unitCost)
            : -Valuation.IssueValue(quantity, unitCost);

        StockBalance updated;

        if (instruction.QuantityDelta > 0)
        {
            updated = balance with
            {
                Quantity = Valuation.RoundQuantity(balance.Quantity + quantity),
                Value = Valuation.RoundMoney(balance.Value + valueDelta),
                AverageCost = Valuation.MovingAverage(priorQuantity, priorValue, quantity, valueDelta),
                Version = balance.Version + 1,
            };
        }
        else
        {
            if (balance.Quantity < quantity)
            {
                throw new Rejection(
                    "INVENTORY_INSUFFICIENT_ON_HAND",
                    "The adjustment exceeds the on-hand quantity of the stock key.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = balance.Quantity.ToString("0.000000"),
                        ["requested"] = quantity.ToString("0.000000"),
                    });
            }

            var remaining = Valuation.RoundQuantity(balance.Quantity - quantity);

            updated = balance with
            {
                Quantity = remaining,
                Value = Math.Max(0, Valuation.RoundMoney(balance.Value + valueDelta)),
                AverageCost = remaining == 0 ? 0 : unitCost,
                Version = balance.Version + 1,
            };
        }

        var thresholdExceeded = Math.Abs(valueDelta) > approvalThreshold;

        if (thresholdExceeded)
        {
            if (!approvalHeld)
            {
                throw new Rejection(
                    "PLATFORM_PERMISSION_DENIED",
                    $"The adjustment exceeds the approval threshold and requires {InventoryPermissions.AdjustApprove}.",
                    new Dictionary<string, string> { ["permission"] = InventoryPermissions.AdjustApprove });
            }

            if (instruction.ApprovalInstanceId is null)
            {
                throw new Rejection(
                    "INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED",
                    "The adjustment value exceeds the configured threshold and requires an approval reference.",
                    new Dictionary<string, string>
                    {
                        ["valueDelta"] = valueDelta.ToString("0.000000"),
                        ["threshold"] = approvalThreshold.ToString("0.000000"),
                    });
            }
        }

        InventoryBalances.Set(database, balance, updated);

        var adjustmentId = instruction.AdjustmentId;
        var postingId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var header = new StockAdjustment
        {
            Id = adjustmentId,
            TenantId = tenantId,
            LegalEntityId = instruction.LegalEntityId,
            Number = number,
            Status = "posted",
            ReasonCode = instruction.ReasonCode,
            EvidenceAttachmentId = instruction.EvidenceAttachmentId,
            ApprovalInstanceId = instruction.ApprovalInstanceId,
            ThresholdExceeded = thresholdExceeded,
            QuantityDelta = instruction.QuantityDelta,
            ValueDelta = valueDelta,
            PostedAt = now,
            Version = 1,
            CreatedAt = now,
            ActorUserId = actorUserId,
            IdempotencyKey = instruction.IdempotencyKey,
            CorrelationId = correlationId,
        };

        var line = new StockAdjustmentLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            AdjustmentId = adjustmentId,
            ItemId = instruction.ItemId,
            WarehouseId = instruction.WarehouseId,
            StorageLocationId = instruction.StorageLocationId,
            LotId = instruction.LotId,
            SerialId = instruction.SerialId,
            StockStatus = instruction.StockStatus,
            QuantityDelta = instruction.QuantityDelta,
            Uom = instruction.Uom,
            UnitCost = unitCost,
            ValueDelta = valueDelta,
            ReversalOfEntryId = instruction.ReversalOfEntryId,
            PostingId = postingId,
        };

        database.StockAdjustments.Add(header);
        database.StockAdjustmentLines.Add(line);
        database.StockLedgerEntries.Add(new StockLedgerEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = instruction.LegalEntityId,
            PostingId = postingId,
            ItemId = instruction.ItemId,
            WarehouseId = instruction.WarehouseId,
            StorageLocationId = instruction.StorageLocationId,
            LotId = instruction.LotId,
            SerialId = instruction.SerialId,
            StockStatus = instruction.StockStatus,
            Quantity = instruction.QuantityDelta,
            UnitCost = unitCost,
            Value = valueDelta,
            Currency = currency,
            SourceModule = "Inventory",
            SourceType = "stock_adjustment",
            SourceId = adjustmentId,
            DocumentNumber = number,
            ActorUserId = actorUserId,
            EventId = eventId,
            CorrelationId = correlationId,
            PostedAt = now,
            ReversalOfEntryId = instruction.ReversalOfEntryId,
        });

        var posting = new StockPosting
        {
            Id = postingId,
            TenantId = tenantId,
            LegalEntityId = instruction.LegalEntityId,
            Kind = "stock_adjustment",
            DocumentNumber = number,
            SourceModule = "Inventory",
            SourceType = InventoryAccounting.StockAdjustmentDocumentType,
            SourceId = adjustmentId,
            TotalValue = Math.Abs(valueDelta),
            Currency = currency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = instruction.IdempotencyKey,
            AccountingStatus = InventoryAccounting.Pending,
        };

        var outbox = Outbox.Create(
            tenantId,
            eventId,
            "StockAdjusted",
            new
            {
                eventId,
                tenantId,
                legalEntityId = instruction.LegalEntityId,
                adjustmentId,
                number,
                accountingStatus = InventoryAccounting.Pending,
                instruction.ItemId,
                instruction.WarehouseId,
                instruction.StorageLocationId,
                instruction.LotId,
                instruction.SerialId,
                stockStatus = instruction.StockStatus,
                quantityDelta = instruction.QuantityDelta,
                valueDelta,
                instruction.ReasonCode,
                instruction.ApprovalInstanceId,
                occurredAt = now,
            },
            now,
            correlationId);

        database.StockPostings.Add(posting);
        Outbox.Add(database, outbox);

        return new AdjustmentOutcome(header, line, posting, outbox);
    }
}

internal static class AdjustmentAccounting
{
    internal static string Key(Guid adjustmentId) => $"inventory-adjustment:{adjustmentId}";

    internal static Task<StockPosting> PostAsync(
        IAccountingPosting accounting,
        InventoryDbContext database,
        LegalEntitySnapshot entity,
        AdjustmentOutcome outcome,
        CancellationToken cancellationToken) =>
        InventoryAccounting.PostAsync(
            accounting,
            database,
            entity,
            outcome.Posting,
            InventoryAccounting.AdjustmentEventType(outcome.Header.ValueDelta),
            InventoryAccounting.StockAdjustmentDocumentType,
            outcome.Header.Id,
            Key(outcome.Header.Id),
            InventoryAccounting.AdjustmentAmountCode,
            Math.Abs(outcome.Header.ValueDelta),
            outcome.Outbox,
            cancellationToken);

    internal static async Task RetryAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        Guid tenantId,
        Guid adjustmentId,
        CancellationToken cancellationToken)
    {
        var valueDelta = await database.StockAdjustments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == adjustmentId)
            .Select(x => (decimal?)x.ValueDelta)
            .FirstOrDefaultAsync(cancellationToken);

        if (valueDelta is null)
        {
            return;
        }

        var postingId = await database.StockAdjustmentLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.AdjustmentId == adjustmentId)
            .Select(x => (Guid?)x.PostingId)
            .FirstOrDefaultAsync(cancellationToken);

        if (postingId is not { } id)
        {
            return;
        }

        var posting = await database.StockPostings
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == id, cancellationToken);

        if (posting is null
            || posting.AccountingStatus is not (InventoryAccounting.Pending or InventoryAccounting.Failed))
        {
            return;
        }

        if (valueDelta.Value == 0)
        {
            var outbox = await InventoryAccounting.FindOutboxAsync(database, tenantId, posting.Id, cancellationToken);
            await InventoryAccounting.MarkPostedAsync(database, posting, outbox, cancellationToken);
            return;
        }

        var entity = await legalEntities.Get(posting.LegalEntityId, cancellationToken);
        var pendingOutbox = await InventoryAccounting.FindOutboxAsync(database, tenantId, posting.Id, cancellationToken);

        await InventoryAccounting.PostAsync(
            InventoryAccounting.Require(services),
            database,
            entity,
            posting,
            InventoryAccounting.AdjustmentEventType(valueDelta.Value),
            InventoryAccounting.StockAdjustmentDocumentType,
            adjustmentId,
            Key(adjustmentId),
            InventoryAccounting.AdjustmentAmountCode,
            Math.Abs(valueDelta.Value),
            pendingOutbox,
            cancellationToken);
    }
}

internal static class StockAdjustmentsEndpoints
{
    internal const string Kind = "stock_adjustment";

    internal static async Task<IResult> Create(
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IConfiguration configuration,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockAdjustmentRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.AdjustManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = InventoryRequest.IdempotencyKey(request);
        var now = DateTimeOffset.UtcNow;

        var existing = await InventoryPostingKeys.FindAsync(database, tenantId, Kind, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            await AdjustmentAccounting.RetryAsync(database, legalEntities, services, tenantId, existing.PostingId, cancellationToken);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, existing.PostingId, cancellationToken));
        }

        InventoryFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        InventoryFormat.EnsureIdentifier(body.ItemId, "itemId");
        InventoryFormat.EnsureIdentifier(body.WarehouseId, "warehouseId");
        InventoryFormat.EnsureIdentifier(body.StorageLocationId, "storageLocationId");

        var status = StockStatusTransitions.EnsureKnown(body.StockStatus);
        var quantity = InventoryFormat.ParseQuantity(body.QuantityDelta, "quantityDelta");
        var reason = (body.ReasonCode ?? "").Trim();

        if (reason.Length is 0 or > 48)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A reason code is required and may not exceed 48 characters.",
                new Dictionary<string, string> { ["reasonCode"] = "Required, at most 48 characters." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        var snapshot = await items.Get(body.ItemId, cancellationToken);
        var settings = await items.GetCompanySettings(body.ItemId, body.LegalEntityId, cancellationToken);
        InventoryItems.EnsureStockManaged(snapshot, settings);

        var baseQuantity = await InventoryItems.BaseQuantityAsync(
            services.GetService<IUomConverter>(),
            snapshot,
            quantity.Value,
            quantity.Uom,
            cancellationToken);

        var lot = body.LotId is { } lotId
            ? await database.Lots.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == lotId, cancellationToken)
            : null;

        var serial = body.SerialId is { } serialId
            ? await database.SerialNumbers.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == serialId, cancellationToken)
            : null;

        InventoryItems.EnsureTracking(snapshot, Math.Abs(baseQuantity), body.LotId, body.SerialId, lot, serial, now);

        var adjustmentId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = Kind,
            IdempotencyKey = idempotencyKey,
            PostingId = adjustmentId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            var actual = await InventoryPostingKeys.FindAsync(database, tenantId, Kind, idempotencyKey, cancellationToken)
                ?? throw new Rejection("INVENTORY_POSTING_REPLAY_FAILED", "The adjustment key exists without its adjustment.");
            await AdjustmentAccounting.RetryAsync(database, legalEntities, services, tenantId, actual.PostingId, cancellationToken);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, actual.PostingId, cancellationToken));
        }

        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "stock_adjustment", body.LegalEntityId),
            cancellationToken)).Value;

        var outcome = await AdjustmentPoster.PostAsync(
            database,
            new AdjustmentInstruction(
                adjustmentId,
                body.LegalEntityId,
                body.ItemId,
                body.WarehouseId,
                body.StorageLocationId,
                body.LotId,
                body.SerialId,
                status,
                baseQuantity,
                snapshot.BaseUom,
                reason,
                body.EvidenceAttachmentId,
                body.ApprovalInstanceId,
                body.ReversalOf,
                idempotencyKey),
            tenantId,
            actorUserId,
            correlationId,
            number,
            now,
            session.Holds(InventoryPermissions.AdjustApprove),
            InventorySettings.AdjustmentApprovalThreshold(configuration),
            entity.BaseCurrency,
            cancellationToken);

        var accounting = outcome.Header.ValueDelta == 0
            ? null
            : InventoryAccounting.Require(services);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (accounting is null)
        {
            await InventoryAccounting.MarkPostedAsync(database, outcome.Posting, outcome.Outbox, cancellationToken);
        }
        else
        {
            await AdjustmentAccounting.PostAsync(accounting, database, entity, outcome, cancellationToken);
        }

        await InventoryAudit.AppendAsync(
            services,
            new AuditEntry(
                "posted",
                "StockAdjustment",
                outcome.Header.Id,
                body.LegalEntityId,
                null,
                new
                {
                    outcome.Header.Number,
                    outcome.Header.QuantityDelta,
                    outcome.Header.ValueDelta,
                    outcome.Header.ReasonCode,
                    outcome.Header.ApprovalInstanceId,
                }),
            cancellationToken);

        return Results.Created(
            $"/api/v1/stock-adjustments/{outcome.Header.Id}",
            View(outcome.Header, outcome.Line, entity.BaseCurrency));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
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

        var query = database.StockAdjustments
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

        var adjustmentIds = rows.Select(x => x.Id).ToList();
        var lines = await database.StockAdjustmentLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && adjustmentIds.Contains(x.AdjustmentId))
            .ToDictionaryAsync(x => x.AdjustmentId, cancellationToken);

        var currencies = new Dictionary<Guid, string>();
        var views = new List<StockAdjustmentView>(rows.Count);

        foreach (var header in rows)
        {
            if (!currencies.TryGetValue(header.LegalEntityId, out var currency))
            {
                currency = (await legalEntities.Get(header.LegalEntityId, cancellationToken)).BaseCurrency;
                currencies[header.LegalEntityId] = currency;
            }

            views.Add(View(header, lines[header.Id], currency));
        }

        return Results.Ok(new PageView<StockAdjustmentView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid stockAdjustmentId,
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        return Results.Ok(await ViewAdjustmentAsync(
            database,
            legalEntities,
            session.RequiredTenantId,
            stockAdjustmentId,
            cancellationToken));
    }

    internal static async Task<StockAdjustmentView> ViewAdjustmentAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid adjustmentId,
        CancellationToken cancellationToken)
    {
        var header = await database.StockAdjustments
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == adjustmentId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No stock adjustment matches the identifier.");

        var line = await database.StockAdjustmentLines
            .AsNoTracking()
            .FirstAsync(x => x.TenantId == tenantId && x.AdjustmentId == adjustmentId, cancellationToken);

        var entity = await legalEntities.Get(header.LegalEntityId, cancellationToken);

        return View(header, line, entity.BaseCurrency);
    }

    internal static StockAdjustmentView View(
        StockAdjustment header,
        StockAdjustmentLine line,
        string currency) => new(
        header.Id,
        header.Number,
        header.LegalEntityId,
        line.ItemId,
        line.WarehouseId,
        line.StorageLocationId,
        line.LotId,
        line.SerialId,
        line.StockStatus,
        InventoryFormat.Quantity(line.QuantityDelta, line.Uom),
        InventoryFormat.Money(line.ValueDelta, currency),
        header.ReasonCode,
        header.EvidenceAttachmentId,
        header.ApprovalInstanceId,
        line.ReversalOfEntryId,
        header.PostedAt,
        header.ActorUserId,
        line.PostingId);
}
