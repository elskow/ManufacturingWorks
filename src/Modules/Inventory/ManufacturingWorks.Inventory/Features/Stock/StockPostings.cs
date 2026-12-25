using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ReservationEntity = ManufacturingWorks.Inventory.Reservation;

namespace ManufacturingWorks.Inventory;

public sealed partial class StockMovementPostings(
    InventoryDbContext database,
    IItemCatalog items,
    ILegalEntityDirectory legalEntities,
    IDocumentNumbering numbering,
    IHttpContextAccessor httpContextAccessor,
    IAuditTrail auditTrail,
    IAccountingPosting accounting,
    IInspectionGate inspectionGate,
    IUomConverter uomConverter,
    IBusinessPartnerDirectory businessPartners,
    IWarehouseDirectory warehouseDirectory) : IStockMovementPostings
{
    private static readonly PostingDefinition GoodsReceipt =
        new("goods_receipt", "GoodsReceiptPosted", "goods_receipt", InspectionSourceType.GoodsReceipt, true, InventoryAccounting.GoodsReceipt);

    private static readonly PostingDefinition GoodsReceiptReversal =
        new("goods_receipt_reversal", "GoodsReceiptReversed", "goods_issue", null, false, InventoryAccounting.GoodsReceiptReversal);

    private static readonly PostingDefinition GoodsIssue =
        new("goods_issue", "GoodsIssuePosted", "goods_issue", null, false, InventoryAccounting.GoodsIssue);

    private static readonly PostingDefinition ProductionOutput =
        new("production_output", "ProductionOutputRecorded", "goods_receipt", InspectionSourceType.ProductionOutput, true, InventoryAccounting.ProductionOutput);

    private static readonly PostingDefinition ProductionIssue =
        new("production_issue", "ProductionIssuePosted", "goods_issue", null, false, InventoryAccounting.ProductionIssue);

    private static readonly PostingDefinition ProductionReturn =
        new("production_return", "ProductionReturnReceived", "goods_receipt", null, true, InventoryAccounting.ProductionOutput);

    private static readonly PostingDefinition SalesReturnReceipt =
        new("sales_return_receipt", "SalesReturnReceived", "goods_receipt", InspectionSourceType.SalesReturn, true, InventoryAccounting.SalesReturnReceipt);

    private static readonly PostingDefinition PurchaseReturnIssue =
        new("purchase_return_issue", "PurchaseReturnIssued", "goods_issue", null, false, InventoryAccounting.NotRequired);

    private sealed record PostingDefinition(
        string Kind,
        string EventType,
        string DocumentType,
        InspectionSourceType? InspectionSource,
        bool IsReceipt,
        string AccountingEventType);

    private sealed record ResolvedLotConsumption(
        Guid LotId,
        decimal Quantity,
        string Uom);

    private sealed record PostingLine(
        Guid ItemId,
        decimal Quantity,
        decimal RejectedQuantity,
        decimal? UnitCost,
        string Uom,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        string StockStatus,
        IReadOnlyList<ResolvedLotConsumption> LotConsumptions,
        Guid? ReservationId,
        int LineNumber,
        decimal ResultAcceptedQuantity,
        decimal ResultRejectedQuantity,
        decimal? LandedCostAmount,
        string Ownership,
        Guid? OwnerPartyId);

    private sealed record PostingContext(
        Guid TenantId,
        Guid ActorUserId,
        string CorrelationId);

    private sealed record PreparedPosting(
        LegalEntitySnapshot Entity,
        List<PostingLine> Lines,
        string ValuationMethod);

    private sealed record ReservationLocks(
        Dictionary<Guid, ReservationEntity> Locked,
        Dictionary<Guid, ReservationEntity> Tracked);

    private sealed record MovementApplication(
        List<StockLedgerEntry> Entries,
        Dictionary<int, StockLedgerEntry> EntryByLineNumber,
        Dictionary<ValuationKey, StockValuation> LockedValuations,
        Dictionary<ValuationKey, StockValuation> Valuations,
        decimal VarianceValue);

    private sealed record PostingDraft(
        bool AccountingRequired,
        StockPosting Posting,
        OutboxMessage Outbox);

    private sealed record PostingCompletion(
        StockPosting Posting,
        IReadOnlyDictionary<Guid, Guid> InspectionReferences);

    public Task<StockMovement> PostGoodsReceipt(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, GoodsReceipt, cancellationToken);

    public Task<StockMovement> PostGoodsReceiptReversal(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, GoodsReceiptReversal, cancellationToken);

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

    public Task<StockMovement> PostProductionReturn(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, ProductionReturn, cancellationToken);

    public Task<StockMovement> PostSalesReturnReceipt(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, SalesReturnReceipt, cancellationToken);

    public Task<StockMovement> PostPurchaseReturnIssue(
        StockMovementRequest request,
        CancellationToken cancellationToken) =>
        PostAsync(request, PurchaseReturnIssue, cancellationToken);

    public Task<decimal?> GetPostingTotalValueAsync(
        Guid tenantId,
        Guid legalEntityId,
        Guid postingId,
        CancellationToken cancellationToken) =>
        database.StockPostings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Id == postingId)
            .Select(x => (decimal?)x.TotalValue)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<StockMovement> PostAsync(
        StockMovementRequest request,
        PostingDefinition definition,
        CancellationToken cancellationToken)
    {
        var context = ReadPostingContext();

        ValidateRequest(request);

        var fingerprint = RequestFingerprint(request);
        var replay = await LoadReplayAsync(
            context.TenantId,
            definition,
            request.IdempotencyKey,
            fingerprint,
            request,
            cancellationToken);

        if (replay is not null)
        {
            return replay;
        }

        var postingId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var prepared = await PreparePostingAsync(request, definition, context.TenantId, now, cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = context.TenantId,
            Kind = definition.Kind,
            IdempotencyKey = request.IdempotencyKey,
            RequestFingerprint = fingerprint,
            PostingId = postingId,
            CreatedAt = now
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var reservedReplay = await TryReservePostingKeyAsync(
            postingKey,
            context.TenantId,
            definition,
            fingerprint,
            request,
            transaction,
            cancellationToken);

        if (reservedReplay is not null)
        {
            return reservedReplay;
        }

        var reservations = await LockReservationsAsync(
            context.TenantId,
            definition,
            prepared.Lines,
            cancellationToken);
        var documentNumber = await ResolveDocumentNumberAsync(request, definition, cancellationToken);
        var eventId = Guid.NewGuid();
        var movement = await ApplyStockMovementsAsync(
            context,
            request,
            definition,
            prepared.Entity,
            prepared.Lines,
            postingId,
            now,
            documentNumber,
            eventId,
            reservations,
            prepared.ValuationMethod,
            cancellationToken);

        RecordValuationAndGenealogyChanges(
            movement,
            prepared.Lines,
            context,
            request.LegalEntityId,
            request.Source,
            documentNumber,
            now);

        var draft = QueuePosting(
            movement,
            context,
            request,
            definition,
            prepared.Entity,
            postingId,
            eventId,
            now,
            documentNumber);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var completion = await CompletePostingAsync(
            draft,
            movement,
            request,
            definition,
            prepared.Entity,
            postingId,
            documentNumber,
            cancellationToken);

        return BuildMovement(
            movement,
            completion,
            prepared.Entity,
            prepared.Lines,
            postingId,
            documentNumber);
    }

    private PostingContext ReadPostingContext()
    {
        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        return new PostingContext(tenantId, actorUserId, correlationId);
    }

    private async Task<StockMovement?> LoadReplayAsync(
        Guid tenantId,
        PostingDefinition definition,
        string idempotencyKey,
        string fingerprint,
        StockMovementRequest request,
        CancellationToken cancellationToken)
    {
        var key = await InventoryPostingKeys.FindAsync(database, tenantId, definition.Kind, idempotencyKey, cancellationToken);

        if (key is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(key.RequestFingerprint)
            && !string.Equals(key.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key is already bound to a different stock movement.",
                "idempotencyKey",
                idempotencyKey);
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
                cancellationToken,
                posting.VarianceValue,
                posting.VarianceAccountingEventType);
        }

        var replayEntries = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PostingId == posting.Id)
            .ToListAsync(cancellationToken);

        var inspectionReferences = await OpenInspectionsAsync(
            replayEntries,
            definition,
            posting.LegalEntityId,
            posting.SourceId,
            cancellationToken);

        var storageLocationIds = new List<Guid>(request.Lines.Count);
        var resultLines = new List<StockMovementResultLine>(request.Lines.Count);

        for (var lineIndex = 0; lineIndex < request.Lines.Count; lineIndex++)
        {
            var line = request.Lines[lineIndex];
            var resolvedLocationId = await InventoryLocations.ResolveAsync(
                warehouseDirectory,
                request.LegalEntityId,
                line.WarehouseId,
                line.StorageLocationId,
                cancellationToken);
            storageLocationIds.Add(resolvedLocationId);
            var rejectedQuantity = Amounts.RoundQuantity(line.RejectedQuantity ?? 0m);
            var acceptedQuantity = Amounts.RoundQuantity(Math.Max(0m, line.Quantity - rejectedQuantity));
            var entry = replayEntries.FirstOrDefault(x =>
                x.ItemId == line.ItemId
                && x.WarehouseId == line.WarehouseId
                && x.StorageLocationId == resolvedLocationId
                && (line.LotId is null || x.LotId == line.LotId)
                && (line.SerialId is null || x.SerialId == line.SerialId));
            string stockStatus;
            if (entry is not null)
            {
                stockStatus = entry.StockStatus;
            }
            else if (definition.IsReceipt && definition.InspectionSource is { } sourceType)
            {
                stockStatus = await ReceiptStatusAsync(
                    line.ItemId,
                    sourceType,
                    posting.LegalEntityId,
                    cancellationToken);
            }
            else
            {
                stockStatus = StockStatuses.Available;
            }

            resultLines.Add(new StockMovementResultLine(
                lineIndex,
                line.ItemId,
                acceptedQuantity,
                rejectedQuantity,
                stockStatus,
                line.WarehouseId,
                resolvedLocationId,
                entry?.LotId ?? line.LotId,
                entry?.SerialId ?? line.SerialId,
                line.ReservationId,
                entry is not null && inspectionReferences.TryGetValue(entry.Id, out var inspectionId)
                    ? inspectionId.ToString()
                    : null,
                entry?.UnitCost));
        }

        return new StockMovement(
            posting.Id,
            posting.DocumentNumber,
            replayEntries.Select(x => x.Id).ToList(),
            posting.TotalValue,
            posting.Currency,
            storageLocationIds,
            resultLines);
    }

    private async Task<StockMovement?> TryReservePostingKeyAsync(
        PostingKey postingKey,
        Guid tenantId,
        PostingDefinition definition,
        string fingerprint,
        StockMovementRequest request,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            return null;
        }

        await transaction.RollbackAsync(cancellationToken);

        return await LoadReplayAsync(tenantId, definition, request.IdempotencyKey, fingerprint, request, cancellationToken)
            ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The posting key exists without its posting.");
    }

    private static string RequestFingerprint(StockMovementRequest request)
    {
        var payload = new
        {
            request.LegalEntityId,
            request.DocumentNumber,
            source = request.Source is null
                ? null
                : new
                {
                    request.Source.Module,
                    request.Source.DocumentType,
                    request.Source.DocumentId,
                    request.Source.DocumentNumber,
                    request.Source.Version
                },
            lines = request.Lines?.Select(line => new
            {
                line.ItemId,
                line.Quantity,
                line.Uom,
                line.WarehouseId,
                line.StorageLocationId,
                line.UnitCost,
                line.LotId,
                line.SerialId,
                line.LotCode,
                line.LotExpiresAt,
                line.SerialCode,
                line.ReservationId,
                line.RejectedQuantity,
                line.LandedCostAmount,
                line.Ownership,
                line.OwnerPartyId,
                lotConsumptions = line.LotConsumptions?.Select(x => new
                {
                    x.LotId,
                    x.Quantity,
                    x.Uom
                }).ToList()
            }).ToList()
        };
        var json = JsonSerializer.Serialize(payload);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }
}
