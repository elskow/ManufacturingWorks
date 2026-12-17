using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

public sealed class StockMovementPostings(
    InventoryDbContext database,
    IItemCatalog items,
    ILegalEntityDirectory legalEntities,
    IDocumentNumbering numbering,
    IHttpContextAccessor httpContextAccessor,
    IAuditTrail auditTrail,
    IAccountingPosting accounting,
    IInspectionGate inspectionGate,
    IUomConverter uomConverter) : IStockMovementPostings
{
    private static readonly PostingDefinition GoodsReceipt =
        new("goods_receipt", "GoodsReceiptPosted", "goods_receipt", InspectionSourceType.GoodsReceipt, true, InventoryAccounting.GoodsReceipt);

    private static readonly PostingDefinition GoodsIssue =
        new("goods_issue", "GoodsIssuePosted", "goods_issue", null, false, InventoryAccounting.GoodsIssue);

    private static readonly PostingDefinition ProductionOutput =
        new("production_output", "ProductionOutputRecorded", "goods_receipt", InspectionSourceType.ProductionOutput, true, InventoryAccounting.ProductionOutput);

    private static readonly PostingDefinition ProductionIssue =
        new("production_issue", "ProductionIssuePosted", "goods_issue", null, false, InventoryAccounting.ProductionIssue);

    private static readonly PostingDefinition SalesReturnReceipt =
        new("sales_return_receipt", "SalesReturnReceived", "goods_receipt", InspectionSourceType.SalesReturn, true, InventoryAccounting.SalesReturnReceipt);

    private sealed record PostingDefinition(
        string Kind,
        string EventType,
        string DocumentType,
        InspectionSourceType? InspectionSource,
        bool IsReceipt,
        string AccountingEventType);

    private sealed record PostingLine(
        Guid ItemId,
        decimal Quantity,
        decimal? UnitCost,
        string Uom,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        string StockStatus,
        IReadOnlyList<Guid>? ParentLotIds);

    public Task<StockMovement> PostGoodsReceipt(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, GoodsReceipt, cancellationToken);

    public Task<StockMovement> PostGoodsIssue(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, GoodsIssue, cancellationToken);

    public Task<StockMovement> PostProductionOutput(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, ProductionOutput, cancellationToken);

    public Task<StockMovement> PostProductionIssue(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, ProductionIssue, cancellationToken);

    public Task<StockMovement> PostSalesReturnReceipt(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, SalesReturnReceipt, cancellationToken);

    private async Task<StockMovement> PostAsync(
        StockMovementRequest request,
        PostingDefinition definition,
        CancellationToken cancellationToken)
    {
        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        ValidateRequest(request);

        var replay = await LoadReplayAsync(tenantId, definition, request.IdempotencyKey, cancellationToken);

        if (replay is not null)
        {
            return replay;
        }

        var postingId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var entity = await legalEntities.Get(request.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        var snapshots = await InventoryItems.SnapshotsAsync(
            items,
            request.Lines.Select(x => x.ItemId),
            cancellationToken);

        var settings = await InventoryItems.SettingsAsync(
            items,
            request.Lines.Select(x => x.ItemId),
            request.LegalEntityId,
            cancellationToken);

        var lots = await InventoryItems.LotsAsync(
            database,
            tenantId,
            request.Lines.Select(x => x.LotId),
            cancellationToken);

        var serials = await InventoryItems.SerialsAsync(
            database,
            tenantId,
            request.Lines.Select(x => x.SerialId),
            cancellationToken);

        var lines = new List<PostingLine>(request.Lines.Count);
        var receiptStatuses = new Dictionary<Guid, string>();

        foreach (var line in request.Lines)
        {
            var item = snapshots[line.ItemId];
            InventoryItems.EnsureStockManaged(item, settings[line.ItemId]);

            var quantity = await InventoryItems.BaseQuantityAsync(
                uomConverter,
                item,
                line.Quantity,
                line.Uom,
                cancellationToken);

            if (quantity <= 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_QUANTITY_INVALID,
                    "A stock movement line requires a positive quantity.",
                    new Dictionary<string, string> { ["quantity"] = quantity.ToString() });
            }

            var lotId = line.LotId;
            var serialId = line.SerialId;

            if (!string.IsNullOrWhiteSpace(line.LotCode))
            {
                if (!item.Tracking.LotTracked)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                        $"The item {item.Code} is not lot-tracked.",
                        new Dictionary<string, string> { ["lotCode"] = "The item is not lot-tracked." });
                }

                var code = InventoryItems.LotCode(line.LotCode);
                var resolved = await InventoryTracking.ResolveLotAsync(
                    database,
                    tenantId,
                    item.ItemId,
                    code,
                    line.LotExpiresAt,
                    definition.IsReceipt,
                    now,
                    cancellationToken);

                if (lotId is { } explicitLot && explicitLot != resolved.Id)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_MISMATCH,
                        "The lot identifier and the lot code refer to different lots.",
                        new Dictionary<string, string> { ["lotCode"] = "Does not match the lot identifier." });
                }

                lotId = resolved.Id;
                lots[resolved.Id] = resolved;
            }

            if (!string.IsNullOrWhiteSpace(line.SerialCode))
            {
                if (!item.Tracking.SerialTracked)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                        $"The item {item.Code} is not serial-tracked.",
                        new Dictionary<string, string> { ["serialCode"] = "The item is not serial-tracked." });
                }

                var code = InventoryItems.SerialCode(line.SerialCode);
                var resolved = await InventoryTracking.ResolveSerialAsync(
                    database,
                    tenantId,
                    item.ItemId,
                    code,
                    lotId,
                    definition.IsReceipt,
                    now,
                    cancellationToken);

                if (serialId is { } explicitSerial && explicitSerial != resolved.Id)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_MISMATCH,
                        "The serial identifier and the serial code refer to different serial numbers.",
                        new Dictionary<string, string> { ["serialCode"] = "Does not match the serial identifier." });
                }

                serialId = resolved.Id;
                serials[resolved.Id] = resolved;
            }

            var lot = lotId is { } resolvedLotId ? lots.GetValueOrDefault(resolvedLotId) : null;
            var serial = serialId is { } resolvedSerialId ? serials.GetValueOrDefault(resolvedSerialId) : null;

            InventoryItems.EnsureTracking(item, quantity, lotId, serialId, lot, serial, now);

            var status = StockStatuses.Available;

            if (definition.IsReceipt)
            {
                if (!receiptStatuses.TryGetValue(item.ItemId, out status))
                {
                    status = await ReceiptStatusAsync(
                        item.ItemId,
                        definition.InspectionSource!.Value,
                        request.LegalEntityId,
                        cancellationToken);
                    receiptStatuses[item.ItemId] = status;
                }
            }

            var baseUnitCost = line.UnitCost is { } providedCost
                ? Valuation.RoundValue(providedCost * line.Quantity / quantity)
                : (decimal?)null;

            lines.Add(new PostingLine(
                item.ItemId,
                quantity,
                baseUnitCost,
                item.BaseUom,
                line.WarehouseId,
                line.StorageLocationId,
                lotId,
                serialId,
                status,
                line.ParentLotIds));
        }

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = definition.Kind,
            IdempotencyKey = request.IdempotencyKey,
            PostingId = postingId,
            CreatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);

            return await LoadReplayAsync(tenantId, definition, request.IdempotencyKey, cancellationToken)
                ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The posting key exists without its posting.");
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Inventory", definition.DocumentType, request.LegalEntityId),
            cancellationToken);

        var documentNumber = allocated.Value;
        var eventId = Guid.NewGuid();
        var entries = new List<StockLedgerEntry>(lines.Count);
        var balances = new Dictionary<StockKey, StockBalance>();

        foreach (var group in lines
                     .GroupBy(x => new { x.ItemId, x.WarehouseId, x.LotId })
                     .OrderBy(x => x.Key.ItemId)
                     .ThenBy(x => x.Key.WarehouseId)
                     .ThenBy(x => x.Key.LotId?.ToString("N") ?? ""))
        {
            foreach (var key in group.Select(Key).Distinct().OrderBy(x => x.Order))
            {
                await InventoryBalances.UpsertAsync(database, tenantId, request.LegalEntityId, key, cancellationToken);
            }

            var rows = await InventoryBalances.LockGroupAsync(
                database,
                tenantId,
                request.LegalEntityId,
                group.Key.ItemId,
                group.Key.WarehouseId,
                group.Key.LotId,
                cancellationToken);

            foreach (var row in rows)
            {
                balances[Key(row)] = row;
            }

            foreach (var line in group.OrderBy(x => Key(x).Order))
            {
                var key = Key(line);

                if (!balances.TryGetValue(key, out var balance))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_CONCURRENCY_CONFLICT,
                        "The balance row could not be locked.",
                        new Dictionary<string, string> { ["itemId"] = line.ItemId.ToString() });
                }

                var groupRows = balances
                    .Where(x => x.Key.ItemId == line.ItemId
                        && x.Key.WarehouseId == line.WarehouseId
                        && x.Key.LotId == line.LotId)
                    .Select(x => x.Value)
                    .ToList();

                var priorQuantity = Valuation.BasisQuantity(groupRows);
                var priorValue = Valuation.BasisValue(groupRows);
                var currentUnitCost = priorQuantity == 0 ? 0 : Valuation.UnitCost(priorQuantity, priorValue);
                var unitCost = currentUnitCost;
                var signedQuantity = line.Quantity;
                var signedValue = 0m;
                StockBalance updated;

                if (definition.IsReceipt)
                {
                    unitCost = line.UnitCost ?? currentUnitCost;
                    signedValue = Valuation.ReceiptValue(line.Quantity, unitCost);
                    var average = Valuation.MovingAverage(priorQuantity, priorValue, line.Quantity, signedValue);

                    updated = balance with
                    {
                        Quantity = Amounts.RoundQuantity(balance.Quantity + line.Quantity),
                        Value = Valuation.RoundValue(balance.Value + signedValue),
                        AverageCost = average,
                        Version = balance.Version + 1,
                    };
                }
                else
                {
                    if (balance.Quantity < line.Quantity)
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                            "The issue exceeds the on-hand quantity of the stock key.",
                            new Dictionary<string, string>
                            {
                                ["itemId"] = line.ItemId.ToString(),
                                ["warehouseId"] = line.WarehouseId.ToString(),
                                ["onHand"] = balance.Quantity.ToString("0.000000"),
                                ["requested"] = line.Quantity.ToString("0.000000"),
                            });
                    }

                    signedQuantity = -line.Quantity;
                    signedValue = -Valuation.IssueValue(line.Quantity, currentUnitCost);
                    var remaining = Amounts.RoundQuantity(balance.Quantity - line.Quantity);

                    updated = balance with
                    {
                        Quantity = remaining,
                        Value = Math.Max(0, Valuation.RoundValue(balance.Value + signedValue)),
                        AverageCost = remaining == 0 ? 0 : currentUnitCost,
                        Version = balance.Version + 1,
                    };
                }

                InventoryBalances.Set(database, balance, updated);
                balances[key] = updated;

                entries.Add(new StockLedgerEntry
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    LegalEntityId = request.LegalEntityId,
                    PostingId = postingId,
                    ItemId = line.ItemId,
                    WarehouseId = line.WarehouseId,
                    StorageLocationId = line.StorageLocationId,
                    LotId = line.LotId,
                    SerialId = line.SerialId,
                    StockStatus = line.StockStatus,
                    Quantity = signedQuantity,
                    UnitCost = unitCost,
                    Value = signedValue,
                    Currency = entity.BaseCurrency,
                    SourceModule = request.Source.Module,
                    SourceType = request.Source.DocumentType,
                    SourceId = request.Source.DocumentId,
                    DocumentNumber = documentNumber,
                    ActorUserId = actorUserId,
                    EventId = eventId,
                    CorrelationId = correlationId,
                    PostedAt = now,
                });
            }
        }

        foreach (var line in lines.Where(x => x.ParentLotIds is { Count: > 0 } && x.LotId is not null))
        {
            foreach (var parentLotId in line.ParentLotIds!)
            {
                database.LotGenealogy.Add(new LotGenealogy
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    LegalEntityId = request.LegalEntityId,
                    InputLotId = parentLotId,
                    OutputLotId = line.LotId!.Value,
                    ProductionOrderId = ProductionOrderId(request.Source),
                    SourceModule = request.Source.Module,
                    SourceType = request.Source.DocumentType,
                    SourceId = request.Source.DocumentId,
                    Quantity = line.Quantity,
                    Uom = line.Uom,
                    CreatedAt = now,
                });
            }
        }

        var totalValue = entries.Sum(x => Math.Abs(x.Value));
        var posting = new StockPosting
        {
            Id = postingId,
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            Kind = definition.Kind,
            DocumentNumber = documentNumber,
            SourceModule = request.Source.Module,
            SourceType = request.Source.DocumentType,
            SourceId = request.Source.DocumentId,
            SourceVersion = request.Source.Version,
            TotalValue = Valuation.RoundValue(totalValue),
            Currency = entity.BaseCurrency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = request.IdempotencyKey,
            AccountingEventType = definition.AccountingEventType,
            AccountingStatus = InventoryAccounting.Pending,
        };

        var outbox = Outbox.Create(
            tenantId,
            eventId,
            definition.EventType,
            new
            {
                eventId,
                tenantId,
                legalEntityId = request.LegalEntityId,
                postingId,
                documentNumber,
                accountingStatus = InventoryAccounting.Pending,
                source = Source(request.Source),
                lines = entries.Select(x => new
                {
                    x.ItemId,
                    x.WarehouseId,
                    x.StorageLocationId,
                    x.LotId,
                    x.SerialId,
                    x.StockStatus,
                    x.Quantity,
                    x.UnitCost,
                    x.Value,
                }),
                totalValue = posting.TotalValue,
                currency = entity.BaseCurrency,
                occurredAt = now,
            },
            now,
            correlationId);

        database.StockLedgerEntries.AddRange(entries);
        database.StockPostings.Add(posting);
        Outbox.Add(database, outbox);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await OpenInspectionsAsync(
            entries,
            definition,
            request.LegalEntityId,
            request.Source.DocumentId,
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "StockPosting",
                postingId,
                request.LegalEntityId,
                null,
                new
                {
                    kind = definition.Kind,
                    documentNumber,
                    totalValue = posting.TotalValue,
                    currency = entity.BaseCurrency,
                }),
            cancellationToken);

        posting = await InventoryAccounting.PostAsync(
            accounting,
            database,
            entity,
            posting,
            definition.AccountingEventType,
            InventoryAccounting.StockPostingDocumentType,
            postingId,
            InventoryAccounting.StockPostingKey(postingId),
            InventoryAccounting.PostingAmountCode,
            posting.TotalValue,
            outbox,
            cancellationToken);

        return new StockMovement(
            postingId,
            documentNumber,
            entries.Select(x => x.Id).ToList(),
            posting.TotalValue,
            entity.BaseCurrency);
    }

    private async Task<string> ReceiptStatusAsync(
        Guid itemId,
        InspectionSourceType sourceType,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        try
        {
            var requirement = await inspectionGate.RequiresInspection(itemId, sourceType, legalEntityId, cancellationToken);
            return requirement.Required ? StockStatuses.QualityHold : StockStatuses.Available;
        }
        catch (Rejection)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUALITY_GATE_UNAVAILABLE,
                "The inspection gate did not answer before the posting deadline.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }
        catch (Exception)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUALITY_GATE_UNAVAILABLE,
                "The inspection gate could not be reached.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }
    }

    private async Task<StockMovement?> LoadReplayAsync(
        Guid tenantId,
        PostingDefinition definition,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var key = await InventoryPostingKeys.FindAsync(database, tenantId, definition.Kind, idempotencyKey, cancellationToken);

        if (key is null)
        {
            return null;
        }

        var posting = await database.StockPostings
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == key.PostingId, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                "The posting key exists without its posting.");

        if (posting.AccountingStatus is InventoryAccounting.Pending or InventoryAccounting.Failed)
        {
            var entity = await legalEntities.Get(posting.LegalEntityId, cancellationToken);
            var outbox = await InventoryAccounting.FindOutboxAsync(database, tenantId, posting.Id, cancellationToken);

            posting = await InventoryAccounting.PostAsync(
                accounting,
                database,
                entity,
                posting,
                definition.AccountingEventType,
                InventoryAccounting.StockPostingDocumentType,
                posting.Id,
                $"inventory:{posting.Id}",
                InventoryAccounting.PostingAmountCode,
                posting.TotalValue,
                outbox,
                cancellationToken);
        }

        var replayEntries = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PostingId == posting.Id)
            .ToListAsync(cancellationToken);

        await OpenInspectionsAsync(
            replayEntries,
            definition,
            posting.LegalEntityId,
            posting.SourceId,
            cancellationToken);

        return new StockMovement(
            posting.Id,
            posting.DocumentNumber,
            replayEntries.Select(x => x.Id).ToList(),
            posting.TotalValue,
            posting.Currency);
    }

    private async Task OpenInspectionsAsync(
        IReadOnlyList<StockLedgerEntry> entries,
        PostingDefinition definition,
        Guid legalEntityId,
        Guid sourceDocumentId,
        CancellationToken cancellationToken)
    {
        if (definition.InspectionSource is not { } sourceType)
        {
            return;
        }

        foreach (var entry in entries.Where(x => x.StockStatus == StockStatuses.QualityHold && x.Quantity > 0))
        {
            await inspectionGate.OpenInspection(
                new OpenInspectionRequest(
                    legalEntityId,
                    entry.ItemId,
                    sourceType,
                    entry.Id.ToString(),
                    sourceDocumentId,
                    entry.LotId,
                    entry.Quantity,
                    null,
                    null),
                cancellationToken);
        }
    }

    private static void ValidateRequest(StockMovementRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An idempotency key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["IdempotencyKey"] = "Required, at most 200 characters." });
        }

        if (request.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (request.Source is null
            || string.IsNullOrWhiteSpace(request.Source.Module)
            || string.IsNullOrWhiteSpace(request.Source.DocumentType)
            || request.Source.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A source document reference is required.",
                new Dictionary<string, string> { ["source"] = "Required." });
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_POSTING_EMPTY,
                "A posting requires at least one movement line.",
                new Dictionary<string, string> { ["lines"] = "At least one line is required." });
        }

        foreach (var line in request.Lines)
        {
            Format.EnsureIdentifier(line.ItemId, "itemId");
            Format.EnsureIdentifier(line.WarehouseId, "warehouseId");
            Format.EnsureIdentifier(line.StorageLocationId, "storageLocationId");
        }
    }

    private static StockKey Key(PostingLine line) => new(
        line.ItemId,
        line.WarehouseId,
        line.StorageLocationId,
        line.LotId,
        line.SerialId,
        line.StockStatus);

    private static StockKey Key(StockBalance balance) => new(
        balance.ItemId,
        balance.WarehouseId,
        balance.StorageLocationId,
        balance.LotId,
        balance.SerialId,
        balance.StockStatus);

    private static Guid? ProductionOrderId(DocumentReference source) =>
        string.Equals(source.Module, "Manufacturing", StringComparison.OrdinalIgnoreCase)
            && string.Equals(source.DocumentType, "production_order", StringComparison.OrdinalIgnoreCase)
                ? source.DocumentId
                : null;

    private static object Source(DocumentReference source) => new
    {
        module = source.Module,
        documentType = source.DocumentType,
        documentId = source.DocumentId,
        documentNumber = source.DocumentNumber,
        version = source.Version,
    };
}
