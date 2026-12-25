using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ReservationEntity = ManufacturingWorks.Inventory.Reservation;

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

    private async Task<PreparedPosting> PreparePostingAsync(
        StockMovementRequest request,
        PostingDefinition definition,
        Guid tenantId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entity = await legalEntities.Get(request.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);
        var valuationMethod = await ResolveValuationMethodAsync(
            tenantId,
            request.LegalEntityId,
            cancellationToken);

        var snapshots = await InventoryItems.SnapshotsAsync(
            items,
            tenantId,
            request.Lines.Select(x => x.ItemId),
            cancellationToken);

        var settings = await InventoryItems.SettingsAsync(
            items,
            tenantId,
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
        var resolvedLocations = new Dictionary<(Guid WarehouseId, Guid? StorageLocationId), Guid>();
        HashSet<Guid>? issuedLotIds = null;

        for (var lineNumber = 0; lineNumber < request.Lines.Count; lineNumber++)
        {
            var line = request.Lines[lineNumber];
            var item = snapshots[line.ItemId];
            InventoryItems.EnsureStockManaged(item, settings[line.ItemId]);

            var quantity = await InventoryItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                item,
                line.Quantity,
                line.Uom,
                cancellationToken);

            if (quantity <= 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_QUANTITY_INVALID,
                    "A stock movement line requires a positive quantity.",
                    new Dictionary<string, string> { ["quantity"] = quantity.ToString(CultureInfo.InvariantCulture) });
            }

            var rejectedQuantity = line.RejectedQuantity is { } rejectedRequest
                ? await InventoryItems.BaseQuantityAsync(
                    uomConverter,
                    tenantId,
                    item,
                    rejectedRequest,
                    line.Uom,
                    cancellationToken)
                : 0m;

            if (rejectedQuantity < 0 || rejectedQuantity > quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_QUANTITY_INVALID,
                    "The rejected quantity must be between zero and the movement quantity.",
                    new Dictionary<string, string>
                    {
                        ["quantity"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["rejectedQuantity"] = rejectedQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var acceptedQuantity = Amounts.RoundQuantity(quantity - rejectedQuantity);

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

            if (definition.IsReceipt && definition.InspectionSource is { } inspectionSource)
            {
                if (!receiptStatuses.TryGetValue(item.ItemId, out status))
                {
                    status = await ReceiptStatusAsync(
                        item.ItemId,
                        inspectionSource,
                        request.LegalEntityId,
                        cancellationToken);
                    receiptStatuses[item.ItemId] = status;
                }
            }

            var baseUnitCost = line.UnitCost is { } providedCost
                ? Valuation.RoundValue(providedCost * line.Quantity / quantity)
                : (decimal?)null;
            var (ownership, ownerPartyId) = await StockOwnership.ResolveAsync(
                businessPartners,
                tenantId,
                line.Ownership,
                line.OwnerPartyId,
                cancellationToken);
            var locationKey = (
                line.WarehouseId,
                line.StorageLocationId is { } requestedLocation && requestedLocation != Guid.Empty
                    ? requestedLocation
                    : (Guid?)null);

            if (!resolvedLocations.TryGetValue(locationKey, out var storageLocationId))
            {
                storageLocationId = await InventoryLocations.ResolveAsync(
                    warehouseDirectory,
                    request.LegalEntityId,
                    line.WarehouseId,
                    locationKey.Item2,
                    cancellationToken);
                resolvedLocations[locationKey] = storageLocationId;
            }

            var reservationId = line.ReservationId is { } requestedReservation && requestedReservation != Guid.Empty
                ? requestedReservation
                : (Guid?)null;
            var lotConsumptions = ResolveLotConsumptions(line, item.BaseUom, acceptedQuantity);

            if (definition == ProductionOutput && lotId is not null)
            {
                issuedLotIds ??= (await database.StockLedgerEntries
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && x.LegalEntityId == request.LegalEntityId
                        && x.SourceModule == request.Source.Module
                        && x.SourceId == request.Source.DocumentId
                        && x.LotId != null
                        && x.Quantity < 0)
                    .Select(x => x.LotId!.Value)
                    .Distinct()
                    .ToListAsync(cancellationToken)).ToHashSet();

                var missingLots = issuedLotIds
                    .Where(issued => lotConsumptions.All(x => x.LotId != issued))
                    .ToList();

                if (missingLots.Count > 0)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_GENEALOGY_CONSUMPTIONS_REQUIRED,
                        "A production receipt into a lot must carry genealogy consumptions for every input lot issued to the order.",
                        new Dictionary<string, string>
                        {
                            ["lotConsumptions"] = $"Missing consumed lots: {string.Join(", ", missingLots)}."
                        });
                }
            }
            var resultAcceptedQuantity = await FromBaseAsync(
                tenantId,
                item,
                acceptedQuantity,
                line.Uom,
                cancellationToken);
            var resultRejectedQuantity = rejectedQuantity == 0m
                ? 0m
                : await FromBaseAsync(
                    tenantId,
                    item,
                    rejectedQuantity,
                    line.Uom,
                    cancellationToken);

            lines.Add(new PostingLine(
                item.ItemId,
                acceptedQuantity,
                rejectedQuantity,
                baseUnitCost,
                item.BaseUom,
                line.WarehouseId,
                storageLocationId,
                lotId,
                serialId,
                status,
                lotConsumptions,
                reservationId,
                lineNumber,
                resultAcceptedQuantity,
                resultRejectedQuantity,
                line.LandedCostAmount is { } landedAmount
                    ? Valuation.RoundValue(landedAmount * acceptedQuantity / quantity)
                    : null,
                ownership,
                ownerPartyId));
        }

        return new PreparedPosting(entity, lines, valuationMethod);
    }

    private async Task<string> ResolveValuationMethodAsync(
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var valuationMethod = await database.InventorySettings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId)
            .Select(x => x.ValuationMethod)
            .FirstOrDefaultAsync(cancellationToken);

        return InventoryValuationMethods.DefaultOr(valuationMethod);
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

    private async Task<ReservationLocks> LockReservationsAsync(
        Guid tenantId,
        PostingDefinition definition,
        IReadOnlyList<PostingLine> lines,
        CancellationToken cancellationToken)
    {
        var lockedReservations = new Dictionary<Guid, ReservationEntity>();
        var trackedReservations = new Dictionary<Guid, ReservationEntity>();

        if (!definition.IsReceipt)
        {
            var reservationIds = lines
                .Where(x => x.ReservationId is not null)
                .Select(x => x.ReservationId!.Value)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();

            if (reservationIds.Length > 0)
            {
                var reservationRows = await database.Reservations
                    .FromSqlInterpolated(
                        $"""
                        SELECT * FROM inventory.reservations
                        WHERE tenant_id = {tenantId}
                          AND id = ANY({reservationIds})
                        ORDER BY id
                        FOR UPDATE
                        """)
                    .AsTracking()
                    .ToListAsync(cancellationToken);

                foreach (var reservation in reservationRows)
                {
                    lockedReservations[reservation.Id] = reservation;
                    trackedReservations[reservation.Id] = reservation;
                }

                var missingReservationId = reservationIds.FirstOrDefault(id => !lockedReservations.ContainsKey(id));

                if (missingReservationId != Guid.Empty)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "No reservation matches the identifier.",
                        new Dictionary<string, string> { ["reservationId"] = missingReservationId.ToString() });
                }
            }
        }

        return new ReservationLocks(lockedReservations, trackedReservations);
    }

    private async Task<string> ResolveDocumentNumberAsync(
        StockMovementRequest request,
        PostingDefinition definition,
        CancellationToken cancellationToken)
    {
        return string.IsNullOrWhiteSpace(request.DocumentNumber)
            ? (await numbering.Allocate(
                new DocumentNumberRequest("Inventory", definition.DocumentType, request.LegalEntityId),
                cancellationToken)).Value
            : request.DocumentNumber.Trim();
    }

    private async Task<MovementApplication> ApplyStockMovementsAsync(
        PostingContext context,
        StockMovementRequest request,
        PostingDefinition definition,
        LegalEntitySnapshot entity,
        IReadOnlyList<PostingLine> lines,
        Guid postingId,
        DateTimeOffset now,
        string documentNumber,
        Guid eventId,
        ReservationLocks reservations,
        string valuationMethod,
        CancellationToken cancellationToken)
    {
        var entries = new List<StockLedgerEntry>(lines.Count);
        var entryByLineNumber = new Dictionary<int, StockLedgerEntry>(lines.Count);
        var balances = new Dictionary<StockKey, StockBalance>();
        var activeLines = lines.Where(x => x.Quantity > 0).ToList();
        var lockedValuations = await InventoryValuations.LockManyAsync(
            database,
            context.TenantId,
            request.LegalEntityId,
            activeLines.Select(x => new ValuationKey(x.ItemId, x.Ownership, x.OwnerPartyId)),
            now,
            cancellationToken);
        var valuations = new Dictionary<ValuationKey, StockValuation>(lockedValuations);

        var orderedLines = activeLines.OrderBy(x => Key(x).Order, StringComparer.Ordinal).ToList();

        foreach (var key in orderedLines.Select(Key).Distinct())
        {
            balances[key] = await InventoryBalances.LockOneAsync(
                database,
                context.TenantId,
                request.LegalEntityId,
                key,
                cancellationToken);
        }

        var useFifo = InventoryValuationMethods.IsFifo(valuationMethod);
        var useStandard = InventoryValuationMethods.IsStandardCost(valuationMethod);
        var standardCosts = useStandard
            ? await InventoryStandardCosts.RequireAsync(
                database,
                context.TenantId,
                request.LegalEntityId,
                orderedLines
                    .Where(x => InventoryValuationMethods.IsValuedStockStatus(x.StockStatus))
                    .Select(x => x.ItemId),
                cancellationToken)
            : [];
        var varianceValue = 0m;
        var issueLayers = new Dictionary<StockKey, List<InventoryCostLayer>>();

        if (useFifo && !definition.IsReceipt)
        {
            foreach (var key in orderedLines.Select(Key).Distinct())
            {
                issueLayers[key] = await InventoryCostLayers.LoadAsync(
                    database,
                    context.TenantId,
                    request.LegalEntityId,
                    key,
                    cancellationToken);
            }
        }

        foreach (var line in orderedLines)
        {
            var key = Key(line);
            var entryId = Guid.NewGuid();
            var balance = balances[key];

                var valuationKey = new ValuationKey(line.ItemId, line.Ownership, line.OwnerPartyId);
                var valuation = valuations[valuationKey];
                var currentUnitCost = InventoryValuations.CurrentUnitCost(valuation);
                var unitCost = currentUnitCost;
                var signedQuantity = line.Quantity;
                var signedValue = 0m;
                StockValuation updatedValuation;
                StockBalance updated;

                if (definition.IsReceipt)
                {
                    var receiptUnitCost = line.UnitCost ?? currentUnitCost;
                    var standardUnitCost = useStandard ? standardCosts[line.ItemId] : 0m;
                    signedValue = useFifo
                        ? ValuationFifo.ReceiptValue(line.Quantity, receiptUnitCost, line.LandedCostAmount ?? 0m)
                        : Valuation.ReceiptValue(line.Quantity, receiptUnitCost);

                    if (!useFifo && line.LandedCostAmount is { } landedCost && landedCost > 0)
                    {
                        signedValue = Valuation.RoundValue(signedValue + landedCost);
                    }

                    if (useStandard)
                    {
                        signedValue = Valuation.ReceiptValue(line.Quantity, standardUnitCost);

                        if (string.Equals(definition.Kind, "goods_receipt", StringComparison.Ordinal)
                            && string.Equals(request.Source.Module, "Procurement", StringComparison.Ordinal)
                            && string.Equals(line.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
                        {
                            var actualValue = Valuation.RoundValue(
                                Valuation.ReceiptValue(
                                    line.Quantity,
                                    line.UnitCost ?? standardUnitCost)
                                + (line.LandedCostAmount ?? 0m));
                            varianceValue = Valuation.RoundValue(varianceValue + actualValue - signedValue);
                        }
                    }

                    var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + line.Quantity);
                    var valueAfter = Valuation.RoundValue(valuation.Value + signedValue);
                    var average = useStandard
                        ? standardUnitCost
                        : useFifo
                            ? ValuationFifo.UnitCost(quantityAfter, valueAfter)
                            : Valuation.MovingAverage(
                                valuation.Quantity,
                                valuation.Value,
                                line.Quantity,
                                signedValue);
                    updatedValuation = valuation with
                    {
                        Quantity = quantityAfter,
                        Value = valueAfter,
                        AverageCost = quantityAfter == 0 ? 0 : average,
                        Version = valuation.Version + 1,
                        UpdatedAt = now
                    };
                    unitCost = useStandard
                        ? standardUnitCost
                        : useFifo
                            ? ValuationFifo.UnitCost(line.Quantity, signedValue)
                            : average;

                    updated = balance with
                    {
                        Quantity = Amounts.RoundQuantity(balance.Quantity + line.Quantity),
                        Value = Valuation.RoundValue(balance.Value + signedValue),
                        AverageCost = InventoryValuations.DisplayAverage(updatedValuation),
                        Version = balance.Version + 1
                    };

                    if (useFifo)
                    {
                        InventoryCostLayers.AddReceipt(
                            database,
                            context.TenantId,
                            request.LegalEntityId,
                            key,
                            line.Quantity,
                            signedValue,
                            entryId,
                            line.LineNumber,
                            now,
                            now);
                    }
                }
                else
                {
                    ReservationEntity? reservation = null;
                    var reservationQuantity = 0m;

                    if (line.ReservationId is { } reservationId)
                    {
                        if (!reservations.Locked.TryGetValue(reservationId, out var matched))
                        {
                            throw new Rejection(
                                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                                "No reservation matches the identifier.",
                                new Dictionary<string, string> { ["reservationId"] = reservationId.ToString() });
                        }

                        reservation = matched;

                        if (matched.TenantId != context.TenantId
                            || matched.LegalEntityId != request.LegalEntityId
                            || matched.ItemId != line.ItemId
                            || matched.WarehouseId != line.WarehouseId
                            || matched.StorageLocationId != line.StorageLocationId
                            || matched.LotId != line.LotId
                            || matched.SerialId != line.SerialId
                            || !string.Equals(matched.StockStatus, line.StockStatus, StringComparison.Ordinal)
                            || !string.Equals(matched.Ownership, line.Ownership, StringComparison.Ordinal)
                            || matched.OwnerPartyId != line.OwnerPartyId)
                        {
                            throw new Rejection(
                                RejectionCodes.INVENTORY_RESERVATION_NOT_OPEN,
                                "The reservation does not match the stock key of the issue line.",
                                new Dictionary<string, string>
                                {
                                    ["reservationId"] = matched.Id.ToString(),
                                    ["status"] = "mismatch"
                                });
                        }

                        var openReservation = StockReservations.OpenQuantity(matched);

                        if (matched.ReleasedAt is not null || matched.ExpiresAt <= now || openReservation <= 0)
                        {
                            throw new Rejection(
                                RejectionCodes.INVENTORY_RESERVATION_NOT_OPEN,
                                "The reservation is not open for consumption.",
                                new Dictionary<string, string>
                                {
                                    ["reservationId"] = matched.Id.ToString(),
                                    ["status"] = matched.ReleasedAt is not null
                                        ? "released"
                                        : openReservation <= 0 && matched.ConsumedQuantity > 0
                                            ? "consumed"
                                            : matched.ExpiresAt <= now
                                                ? "expired"
                                                : "closed"
                                });
                        }

                        if (line.Quantity > openReservation)
                        {
                            throw new Rejection(
                                RejectionCodes.INVENTORY_RESERVATION_EXCEEDS_OPEN,
                                "The issue exceeds the open quantity of the reservation.",
                                new Dictionary<string, string>
                                {
                                    ["open"] = openReservation.ToString("0.000000", CultureInfo.InvariantCulture),
                                    ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                                    ["reservationId"] = matched.Id.ToString()
                                });
                        }

                        reservationQuantity = line.Quantity;
                    }

                    if (balance.Quantity < line.Quantity)
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                            "The issue exceeds the on-hand quantity of the stock key.",
                            new Dictionary<string, string>
                            {
                                ["itemId"] = line.ItemId.ToString(),
                                ["warehouseId"] = line.WarehouseId.ToString(),
                                ["onHand"] = balance.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                                ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                            });
                    }

                    var reservedAfter = reservationQuantity > 0
                        ? Math.Max(0, Amounts.RoundQuantity(balance.Reserved - reservationQuantity))
                        : balance.Reserved;
                    var available = Amounts.RoundQuantity(balance.Quantity - reservedAfter);

                    if (available < line.Quantity)
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE,
                            "The issue exceeds the eligible available quantity of the stock key.",
                            new Dictionary<string, string>
                            {
                                ["itemId"] = line.ItemId.ToString(),
                                ["warehouseId"] = line.WarehouseId.ToString(),
                                ["available"] = available.ToString("0.000000", CultureInfo.InvariantCulture),
                                ["reserved"] = reservedAfter.ToString("0.000000", CultureInfo.InvariantCulture),
                                ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                            });
                    }

                    if (valuation.Quantity < line.Quantity)
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                            "The issue exceeds the legal-entity on-hand quantity.",
                            new Dictionary<string, string>
                            {
                                ["itemId"] = line.ItemId.ToString(),
                                ["onHand"] = valuation.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                                ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                            });
                    }

                    if (reservationQuantity > 0 && reservation is not null)
                    {
                        var consumedQuantity = Amounts.RoundQuantity(reservation.ConsumedQuantity + reservationQuantity);
                        var remainingOpen = Amounts.RoundQuantity(
                            reservation.Quantity - reservation.ReleasedQuantity - consumedQuantity);
                        var updatedReservation = reservation with
                        {
                            ConsumedQuantity = consumedQuantity,
                            ConsumedAt = now,
                            Version = reservation.Version + 1
                        };

                        database.Entry(reservations.Tracked[reservation.Id]).CurrentValues.SetValues(updatedReservation);
                        reservations.Locked[reservation.Id] = updatedReservation;
                        database.ReservationConsumptions.Add(new ReservationConsumptionRecord
                        {
                            Id = Guid.NewGuid(),
                            TenantId = context.TenantId,
                            IdempotencyKey = $"posting:{postingId:N}:{line.LineNumber}:{reservation.Id:N}",
                            ReservationId = reservation.Id,
                            Quantity = reservationQuantity,
                            RemainingOpenQuantity = remainingOpen,
                            CreatedAt = now
                        });

                        var consumedEventId = Guid.NewGuid();

                        OutboxWriter<OutboxMessage>.Add(
                            database,
                            OutboxWriter<OutboxMessage>.Create(
                                context.TenantId,
                                consumedEventId,
                                "ReservationConsumed",
                                new
                                {
                                    eventId = consumedEventId,
                                    tenantId = context.TenantId,
                                    legalEntityId = reservation.LegalEntityId,
                                    reservationId = reservation.Id,
                                    reservation.ItemId,
                                    reservation.WarehouseId,
                                    reservation.StorageLocationId,
                                    reservation.LotId,
                                    reservation.SerialId,
                                    ownership = reservation.Ownership,
                                    ownerPartyId = reservation.OwnerPartyId,
                                    quantity = reservationQuantity,
                                    consumedQuantity,
                                    remainingOpenQuantity = remainingOpen,
                                    uom = reservation.Uom,
                                    postingId,
                                    demand = new
                                    {
                                        module = reservation.DemandModule,
                                        documentType = reservation.DemandType,
                                        documentId = reservation.DemandId
                                    },
                                    occurredAt = now
                                },
                                now,
                                context.CorrelationId));
                    }

                    var quantityAfter = Amounts.RoundQuantity(valuation.Quantity - line.Quantity);
                    var remaining = Amounts.RoundQuantity(balance.Quantity - line.Quantity);

                    if (useFifo)
                    {
                        var allocations = InventoryCostLayers.Consume(
                            database,
                            issueLayers[key],
                            line.Quantity,
                            context.TenantId,
                            entryId,
                            line.LineNumber,
                            now);
                        var issueValue = ValuationFifo.TotalValue(allocations);
                        var valueAfter = quantityAfter == 0
                            ? 0
                            : Math.Max(0m, Valuation.RoundValue(valuation.Value - issueValue));
                        unitCost = ValuationFifo.UnitCost(line.Quantity, issueValue);
                        signedQuantity = -line.Quantity;
                        signedValue = -issueValue;
                        updatedValuation = valuation with
                        {
                            Quantity = quantityAfter,
                            Value = valueAfter,
                            AverageCost = quantityAfter == 0 ? 0 : ValuationFifo.UnitCost(quantityAfter, valueAfter),
                            Version = valuation.Version + 1,
                            UpdatedAt = now
                        };
                        updated = balance with
                        {
                            Quantity = remaining,
                            Reserved = reservedAfter,
                            Value = remaining == 0
                                ? 0
                                : Math.Max(0, Valuation.RoundValue(balance.Value - issueValue)),
                            AverageCost = remaining == 0 ? 0 : InventoryValuations.DisplayAverage(updatedValuation),
                            Version = balance.Version + 1
                        };
                    }
                    else if (useStandard)
                    {
                        var issueUnitCost = standardCosts[line.ItemId];
                        var issueValue = quantityAfter == 0
                            ? valuation.Value
                            : Valuation.IssueValue(line.Quantity, issueUnitCost);
                        unitCost = issueUnitCost;
                        signedQuantity = -line.Quantity;
                        signedValue = -issueValue;
                        updatedValuation = valuation with
                        {
                            Quantity = quantityAfter,
                            Value = quantityAfter == 0
                                ? 0
                                : Math.Max(0m, Valuation.RoundValue(valuation.Value - issueValue)),
                            AverageCost = quantityAfter == 0 ? 0 : issueUnitCost,
                            Version = valuation.Version + 1,
                            UpdatedAt = now
                        };
                        updated = balance with
                        {
                            Quantity = remaining,
                            Reserved = reservedAfter,
                            Value = remaining == 0
                                ? 0
                                : Math.Max(0, Valuation.RoundValue(balance.Value - issueValue)),
                            AverageCost = remaining == 0 ? 0 : InventoryValuations.DisplayAverage(updatedValuation),
                            Version = balance.Version + 1
                        };
                    }
                    else
                    {
                        var issueUnitCost = line.UnitCost ?? currentUnitCost;
                        var issueValue = quantityAfter == 0
                            ? valuation.Value
                            : Valuation.IssueValue(line.Quantity, issueUnitCost);
                        unitCost = issueUnitCost;
                        signedQuantity = -line.Quantity;
                        signedValue = -issueValue;
                        updatedValuation = valuation with
                        {
                            Quantity = quantityAfter,
                            Value = Valuation.RoundValue(valuation.Value + signedValue),
                            AverageCost = quantityAfter == 0 ? 0 : issueUnitCost,
                            Version = valuation.Version + 1,
                            UpdatedAt = now
                        };
                        updated = balance with
                        {
                            Quantity = remaining,
                            Reserved = reservedAfter,
                            Value = Math.Max(0, Valuation.RoundValue(balance.Value + signedValue)),
                            AverageCost = remaining == 0 ? 0 : InventoryValuations.DisplayAverage(updatedValuation),
                            Version = balance.Version + 1
                        };
                    }
                }

                valuations[valuationKey] = updatedValuation;
                InventoryBalances.Set(database, balance, updated);
                balances[key] = updated;

                var entry = new StockLedgerEntry
                {
                    Id = entryId,
                    TenantId = context.TenantId,
                    LegalEntityId = request.LegalEntityId,
                    PostingId = postingId,
                    ItemId = line.ItemId,
                    WarehouseId = line.WarehouseId,
                    StorageLocationId = line.StorageLocationId,
                    LotId = line.LotId,
                    SerialId = line.SerialId,
                    StockStatus = line.StockStatus,
                    Ownership = line.Ownership,
                    OwnerPartyId = line.OwnerPartyId,
                    Quantity = signedQuantity,
                    UnitCost = unitCost,
                    Value = signedValue,
                    Currency = entity.BaseCurrency,
                    SourceModule = request.Source.Module,
                    SourceType = request.Source.DocumentType,
                    SourceId = request.Source.DocumentId,
                    DocumentNumber = documentNumber,
                    ActorUserId = context.ActorUserId,
                    EventId = eventId,
                    CorrelationId = context.CorrelationId,
                    PostedAt = now
                };
                entries.Add(entry);
                entryByLineNumber[line.LineNumber] = entry;
        }

        return new MovementApplication(entries, entryByLineNumber, lockedValuations, valuations, Valuation.RoundValue(varianceValue));
    }

    private void RecordValuationAndGenealogyChanges(
        MovementApplication movement,
        IReadOnlyList<PostingLine> lines,
        PostingContext context,
        Guid legalEntityId,
        DocumentReference source,
        string documentNumber,
        DateTimeOffset now)
    {
        var beforeValuations = movement.LockedValuations.ToDictionary(x => x.Key, x => x.Value with { });
        InventoryValuations.Commit(database, movement.LockedValuations, movement.Valuations);

        foreach (var (valuationKey, updatedValuation) in movement.Valuations)
        {
            InventoryValuations.EnqueueChanged(
                database,
                context.TenantId,
                beforeValuations[valuationKey],
                updatedValuation,
                documentNumber,
                now,
                context.CorrelationId);
        }

        foreach (var line in lines.Where(x => x.LotConsumptions is { Count: > 0 } && x.LotId is not null))
        {
            foreach (var consumption in line.LotConsumptions)
            {
                database.LotGenealogy.Add(new LotGenealogy
                {
                    Id = Guid.NewGuid(),
                    TenantId = context.TenantId,
                    LegalEntityId = legalEntityId,
                    InputLotId = consumption.LotId,
                    OutputLotId = line.LotId!.Value,
                    ProductionOrderId = ProductionOrderId(source),
                    SourceModule = source.Module,
                    SourceType = source.DocumentType,
                    SourceId = source.DocumentId,
                    Quantity = consumption.Quantity,
                    Uom = consumption.Uom,
                    CreatedAt = now
                });
            }
        }
    }

    private PostingDraft QueuePosting(
        MovementApplication movement,
        PostingContext context,
        StockMovementRequest request,
        PostingDefinition definition,
        LegalEntitySnapshot entity,
        Guid postingId,
        Guid eventId,
        DateTimeOffset now,
        string documentNumber)
    {
        var entries = movement.Entries;
        var totalValue = entries
            .Where(x => string.Equals(x.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
            .Sum(x => Math.Abs(x.Value));
        var accountingRequired = entries.Any(x => string.Equals(x.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
            && !string.Equals(definition.AccountingEventType, InventoryAccounting.NotRequired, StringComparison.Ordinal);
        var initialAccountingStatus = accountingRequired
            ? InventoryAccounting.Pending
            : InventoryAccounting.NotRequired;
        var varianceEventType = movement.VarianceValue > 0m
            ? InventoryAccounting.PurchasePriceVarianceLoss
            : movement.VarianceValue < 0m
                ? InventoryAccounting.PurchasePriceVarianceGain
                : null;
        var posting = new StockPosting
        {
            Id = postingId,
            TenantId = context.TenantId,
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
            ActorUserId = context.ActorUserId,
            CorrelationId = context.CorrelationId,
            IdempotencyKey = request.IdempotencyKey,
            AccountingEventType = definition.AccountingEventType,
            AccountingStatus = initialAccountingStatus,
            VarianceValue = movement.VarianceValue,
            VarianceAccountingEventType = varianceEventType,
            VarianceAccountingStatus = varianceEventType is null
                ? InventoryAccounting.NotRequired
                : InventoryAccounting.Pending
        };

        var outbox = OutboxWriter<OutboxMessage>.Create(
            context.TenantId,
            eventId,
            definition.EventType,
            new
            {
                eventId,
                tenantId = context.TenantId,
                legalEntityId = request.LegalEntityId,
                postingId,
                documentNumber,
                accountingStatus = initialAccountingStatus,
                varianceValue = movement.VarianceValue,
                varianceEventType,
                varianceAccountingStatus = varianceEventType is null
                    ? InventoryAccounting.NotRequired
                    : InventoryAccounting.Pending,
                source = Source(request.Source),
                lines = entries.Select(x => new
                {
                    x.ItemId,
                    x.WarehouseId,
                    x.StorageLocationId,
                    x.LotId,
                    x.SerialId,
                    x.StockStatus,
                    x.Ownership,
                    x.OwnerPartyId,
                    x.Quantity,
                    x.UnitCost,
                    x.Value
                }),
                totalValue = posting.TotalValue,
                currency = entity.BaseCurrency,
                occurredAt = now
            },
            now,
            context.CorrelationId);

        database.StockLedgerEntries.AddRange(entries);
        database.StockPostings.Add(posting);
        OutboxWriter<OutboxMessage>.Add(database, outbox);

        return new PostingDraft(accountingRequired, posting, outbox);
    }

    private async Task<PostingCompletion> CompletePostingAsync(
        PostingDraft draft,
        MovementApplication movement,
        StockMovementRequest request,
        PostingDefinition definition,
        LegalEntitySnapshot entity,
        Guid postingId,
        string documentNumber,
        CancellationToken cancellationToken)
    {
        var inspectionReferences = await OpenInspectionsAsync(
            movement.Entries,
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
                    totalValue = draft.Posting.TotalValue,
                    currency = entity.BaseCurrency
                }),
            cancellationToken);

        var posting = draft.Posting;

        if (draft.AccountingRequired)
        {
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
                draft.Outbox,
                cancellationToken,
                posting.VarianceValue,
                posting.VarianceAccountingEventType);
        }

        return new PostingCompletion(posting, inspectionReferences);
    }

    private static StockMovement BuildMovement(
        MovementApplication movement,
        PostingCompletion completion,
        LegalEntitySnapshot entity,
        IReadOnlyList<PostingLine> lines,
        Guid postingId,
        string documentNumber)
    {
        return new StockMovement(
            postingId,
            documentNumber,
            movement.Entries.Select(x => x.Id).ToList(),
            completion.Posting.TotalValue,
            entity.BaseCurrency,
            lines.Select(x => x.StorageLocationId).ToList(),
            lines
                .Select(x =>
                {
                    movement.EntryByLineNumber.TryGetValue(x.LineNumber, out var entry);
                    return new StockMovementResultLine(
                        x.LineNumber,
                        x.ItemId,
                        x.ResultAcceptedQuantity,
                        x.ResultRejectedQuantity,
                        x.StockStatus,
                        x.WarehouseId,
                        x.StorageLocationId,
                        x.LotId,
                        x.SerialId,
                        x.ReservationId,
                        entry is not null && completion.InspectionReferences.TryGetValue(entry.Id, out var inspectionId)
                            ? inspectionId.ToString()
                            : null,
                        entry?.UnitCost);
                })
                .ToList());
    }

    private async Task<decimal> FromBaseAsync(
        Guid tenantId,
        ItemSnapshot item,
        decimal baseQuantity,
        string requestedUom,
        CancellationToken cancellationToken)
    {
        var uom = requestedUom.Trim();

        if (string.Equals(uom, item.BaseUom, StringComparison.OrdinalIgnoreCase))
        {
            return Amounts.RoundQuantity(baseQuantity);
        }

        return Amounts.RoundQuantity(await uomConverter.Convert(
            tenantId,
            baseQuantity,
            item.BaseUom,
            uom,
            item.ItemId,
            cancellationToken));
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
                new Dictionary<string, string> { ["idempotencyKey"] = idempotencyKey });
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

    private async Task<IReadOnlyDictionary<Guid, Guid>> OpenInspectionsAsync(
        IReadOnlyList<StockLedgerEntry> entries,
        PostingDefinition definition,
        Guid legalEntityId,
        Guid sourceDocumentId,
        CancellationToken cancellationToken)
    {
        var references = new Dictionary<Guid, Guid>();

        if (definition.InspectionSource is not { } sourceType)
        {
            return references;
        }

        foreach (var entry in entries.Where(x => x.StockStatus == StockStatuses.QualityHold && x.Quantity > 0))
        {
            var inspectionId = await inspectionGate.OpenInspection(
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

            if (inspectionId is { } id)
            {
                references[entry.Id] = id;
            }
        }

        return references;
    }

    private static IReadOnlyList<ResolvedLotConsumption> ResolveLotConsumptions(
        StockMovementLine line,
        string baseUom,
        decimal acceptedQuantity)
    {
        if (line.LotConsumptions is null || line.LotConsumptions.Count == 0 || acceptedQuantity <= 0)
        {
            return [];
        }

        var resolved = new List<ResolvedLotConsumption>(line.LotConsumptions.Count);

        foreach (var consumption in line.LotConsumptions)
        {
            if (consumption.LotId == Guid.Empty || consumption.Quantity <= 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_QUANTITY_INVALID,
                    "A consumed lot carries a lot identifier and a positive quantity.",
                    new Dictionary<string, string>
                    {
                        ["lotId"] = consumption.LotId.ToString(),
                        ["quantity"] = consumption.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var requestedUom = string.IsNullOrWhiteSpace(consumption.Uom) ? line.Uom : consumption.Uom;
            decimal quantity;
            string uom;

            if (string.Equals(requestedUom, line.Uom, StringComparison.OrdinalIgnoreCase))
            {
                quantity = Amounts.RoundQuantity(consumption.Quantity * acceptedQuantity / line.Quantity);
                uom = baseUom;
            }
            else
            {
                quantity = Amounts.RoundQuantity(consumption.Quantity);
                uom = consumption.Uom!;
            }

            if (quantity <= 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_QUANTITY_INVALID,
                    "A consumed lot quantity must be positive after unit conversion.",
                    new Dictionary<string, string> { ["lotId"] = consumption.LotId.ToString() });
            }

            resolved.Add(new ResolvedLotConsumption(consumption.LotId, quantity, uom));
        }

        return resolved;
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

        if (request.DocumentNumber is { Length: > 64 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A document number may not exceed 64 characters.",
                new Dictionary<string, string> { ["documentNumber"] = "At most 64 characters." });
        }

        foreach (var line in request.Lines)
        {
            Format.EnsureIdentifier(line.ItemId, "itemId");
            Format.EnsureIdentifier(line.WarehouseId, "warehouseId");
        }
    }

    private static StockKey Key(PostingLine line) => new(
        line.ItemId,
        line.WarehouseId,
        line.StorageLocationId,
        line.LotId,
        line.SerialId,
        line.StockStatus,
        line.Ownership,
        line.OwnerPartyId);

    private static StockKey Key(StockBalance balance) => new(
        balance.ItemId,
        balance.WarehouseId,
        balance.StorageLocationId,
        balance.LotId,
        balance.SerialId,
        balance.StockStatus,
        balance.Ownership,
        balance.OwnerPartyId);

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
        version = source.Version
    };
}
