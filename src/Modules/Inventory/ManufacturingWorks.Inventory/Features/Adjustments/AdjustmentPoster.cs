using System.Globalization;
using ManufacturingWorks.Contracts.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class AdjustmentStatuses
{
    internal const string PendingApproval = "pending_approval";
    internal const string Posted = "posted";
    internal const string Rejected = "rejected";
    internal const decimal ApprovalRatio = 0.01m;
}

internal sealed record AdjustmentInstruction(
    Guid AdjustmentId,
    Guid PostingId,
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
    Guid? ReversalOfEntryId,
    string IdempotencyKey,
    string Ownership,
    Guid? OwnerPartyId,
    decimal? ExplicitUnitCost = null,
    bool BypassApproval = false,
    Guid? LedgerEntryId = null);

internal sealed record AdjustmentComputation(
    decimal UnitCost,
    decimal ValueDelta,
    decimal DisplayAverage,
    bool RequiresApproval,
    StockValuation? UpdatedValuation,
    StockBalance UpdatedBalance);

internal sealed record AdjustmentPreview(
    StockValuation Valuation,
    StockBalance Balance,
    AdjustmentComputation Computation);

internal sealed record AdjustmentOutcome(
    StockAdjustment Header,
    StockAdjustmentLine Line,
    StockPosting Posting,
    OutboxMessage Outbox);

internal static class AdjustmentPoster
{
    internal static async Task<AdjustmentPreview> PrepareAsync(
        InventoryDbContext database,
        AdjustmentInstruction instruction,
        Guid tenantId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        bool applyFifo = false)
    {
        if (instruction.QuantityDelta == 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_EMPTY,
                "An adjustment requires a non-zero quantity delta.",
                new Dictionary<string, string> { ["quantityDelta"] = "Non-zero." });
        }

        StockLedgerEntry? originalEntry = null;

        if (instruction.ReversalOfEntryId is { } reversalOf)
        {
            var original = await database.StockLedgerEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.LegalEntityId == instruction.LegalEntityId && x.Id == reversalOf,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.INVENTORY_REVERSAL_SOURCE_REQUIRED,
                    "The referenced ledger entry does not exist in this legal entity.",
                    new Dictionary<string, string> { ["reversalOf"] = reversalOf.ToString() });

            if (original.ItemId != instruction.ItemId
                || original.WarehouseId != instruction.WarehouseId
                || original.StorageLocationId != instruction.StorageLocationId
                || original.LotId != instruction.LotId
                || original.SerialId != instruction.SerialId
                || !string.Equals(original.StockStatus, instruction.StockStatus, StringComparison.Ordinal)
                || !string.Equals(original.Ownership, instruction.Ownership, StringComparison.Ordinal)
                || original.OwnerPartyId != instruction.OwnerPartyId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_REVERSAL_SOURCE_REQUIRED,
                    "The reversal must target the same stock key as the original ledger entry.",
                    new Dictionary<string, string> { ["reversalOf"] = reversalOf.ToString() });
            }

            if (instruction.QuantityDelta != -original.Quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_REVERSAL_QUANTITY_MISMATCH,
                    "A reversal must negate the original entry quantity exactly.",
                    new Dictionary<string, string>
                    {
                        ["reversalOf"] = reversalOf.ToString(),
                        ["quantityDelta"] = $"The exact data is {-original.Quantity:0.######}."
                    });
            }

            var alreadyReversed = await database.StockLedgerEntries
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == instruction.LegalEntityId
                        && x.ReversalOfEntryId == reversalOf,
                    cancellationToken);

            if (!alreadyReversed)
            {
                var pendingAdjustmentIds = await database.StockAdjustmentLines
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && x.ReversalOfEntryId == reversalOf
                        && x.AdjustmentId != instruction.AdjustmentId)
                    .Select(x => x.AdjustmentId)
                    .ToListAsync(cancellationToken);

                alreadyReversed = pendingAdjustmentIds.Count > 0
                    && await database.StockAdjustments
                        .AsNoTracking()
                        .AnyAsync(
                            x => x.TenantId == tenantId
                                && pendingAdjustmentIds.Contains(x.Id)
                                && x.Status != AdjustmentStatuses.Rejected,
                            cancellationToken);
            }

            if (alreadyReversed)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_REVERSAL_ALREADY_POSTED,
                    "The original ledger entry has already been reversed.",
                    new Dictionary<string, string> { ["reversalOf"] = reversalOf.ToString() });
            }

            originalEntry = original;
        }

        var valuation = await InventoryValuations.LockAsync(
            database,
            tenantId,
            instruction.LegalEntityId,
            instruction.ItemId,
            now,
            cancellationToken,
            instruction.Ownership,
            instruction.OwnerPartyId);
        var key = new StockKey(
            instruction.ItemId,
            instruction.WarehouseId,
            instruction.StorageLocationId,
            instruction.LotId,
            instruction.SerialId,
            instruction.StockStatus,
            instruction.Ownership,
            instruction.OwnerPartyId);
        var balance = await InventoryBalances.LockOneAsync(
            database,
            tenantId,
            instruction.LegalEntityId,
            key,
            cancellationToken);
        var valuationMethod = await InventorySettingLookup.ValuationMethodAsync(
            database,
            tenantId,
            instruction.LegalEntityId,
            cancellationToken);
        var useFifo = InventoryValuationMethods.IsFifo(valuationMethod);
        var useStandard = InventoryValuationMethods.IsStandardCost(valuationMethod);
        var computation = originalEntry is not null
            ? useFifo && InventoryValuationMethods.IsValuedStockStatus(instruction.StockStatus)
                ? await ComputeFifoReversalAsync(
                    database,
                    tenantId,
                    instruction,
                    originalEntry,
                    valuation,
                    balance,
                    now,
                    applyFifo,
                    cancellationToken)
                : ComputeReversal(instruction, originalEntry, valuation, balance, now)
            : useFifo && InventoryValuationMethods.IsValuedStockStatus(instruction.StockStatus)
                ? await ComputeFifoAsync(
                    database,
                    tenantId,
                    instruction,
                    valuation,
                    balance,
                    now,
                    applyFifo,
                    cancellationToken)
                : useStandard && InventoryValuationMethods.IsValuedStockStatus(instruction.StockStatus)
                    ? await ComputeStandardAsync(
                        database,
                        tenantId,
                        instruction,
                        valuation,
                        balance,
                        now,
                        cancellationToken)
                    : Compute(instruction, valuation, balance, now);

        return new AdjustmentPreview(valuation, balance, computation);
    }

    internal static (StockAdjustment Header, StockAdjustmentLine Line) BuildPending(
        AdjustmentInstruction instruction,
        AdjustmentPreview preview,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        string number,
        DateTimeOffset now,
        Guid approvalInstanceId) => (
        new StockAdjustment
        {
            Id = instruction.AdjustmentId,
            TenantId = tenantId,
            LegalEntityId = instruction.LegalEntityId,
            Number = number,
            Status = AdjustmentStatuses.PendingApproval,
            ReasonCode = instruction.ReasonCode,
            EvidenceAttachmentId = instruction.EvidenceAttachmentId,
            ApprovalInstanceId = approvalInstanceId,
            ThresholdExceeded = true,
            QuantityDelta = instruction.QuantityDelta,
            ValueDelta = preview.Computation.ValueDelta,
            PostedAt = null,
            Version = 1,
            CreatedAt = now,
            ActorUserId = actorUserId,
            IdempotencyKey = instruction.IdempotencyKey,
            CorrelationId = correlationId
        },
        new StockAdjustmentLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            AdjustmentId = instruction.AdjustmentId,
            ItemId = instruction.ItemId,
            WarehouseId = instruction.WarehouseId,
            StorageLocationId = instruction.StorageLocationId,
            LotId = instruction.LotId,
            SerialId = instruction.SerialId,
            StockStatus = instruction.StockStatus,
            Ownership = instruction.Ownership,
            OwnerPartyId = instruction.OwnerPartyId,
            QuantityDelta = instruction.QuantityDelta,
            Uom = instruction.Uom,
            UnitCost = preview.Computation.UnitCost,
            ValueDelta = preview.Computation.ValueDelta,
            ReversalOfEntryId = instruction.ReversalOfEntryId,
            PostingId = instruction.PostingId
        });

    internal static async Task<AdjustmentOutcome> PostAsync(
        InventoryDbContext database,
        AdjustmentInstruction instruction,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        string number,
        DateTimeOffset now,
        string currency,
        StockAdjustment? existingHeader,
        StockAdjustmentLine? existingLine,
        Guid? approvalInstanceId,
        CancellationToken cancellationToken)
    {
        instruction = instruction with { LedgerEntryId = instruction.LedgerEntryId ?? Guid.NewGuid() };
        var prepared = await PrepareAsync(database, instruction, tenantId, now, cancellationToken, applyFifo: true);
        var computation = prepared.Computation;

        if (computation.UpdatedValuation is { } updatedValuation)
        {
            var beforeValuation = prepared.Valuation with { };
            InventoryValuations.Set(database, prepared.Valuation, updatedValuation);
            InventoryValuations.EnqueueChanged(
                database,
                tenantId,
                beforeValuation,
                updatedValuation,
                existingHeader?.Number ?? number,
                now,
                correlationId);
        }

        InventoryBalances.Set(database, prepared.Balance, computation.UpdatedBalance);

        var adjustmentId = instruction.AdjustmentId;
        var postingId = existingLine?.PostingId ?? (instruction.PostingId == Guid.Empty
            ? Guid.NewGuid()
            : instruction.PostingId);
        var eventId = Guid.NewGuid();
        var resolvedApprovalInstanceId = approvalInstanceId ?? existingHeader?.ApprovalInstanceId;
        var resolvedNumber = existingHeader?.Number ?? number;
        var thresholdExceeded = existingHeader?.ThresholdExceeded
            ?? (!instruction.BypassApproval && computation.RequiresApproval);

        StockAdjustment header;
        StockAdjustmentLine line;

        if (existingHeader is not null && existingLine is not null)
        {
            header = existingHeader with
            {
                Status = AdjustmentStatuses.Posted,
                ApprovalInstanceId = resolvedApprovalInstanceId,
                ThresholdExceeded = thresholdExceeded,
                ValueDelta = computation.ValueDelta,
                PostedAt = now,
                Version = existingHeader.Version + 1
            };
            line = existingLine with
            {
                UnitCost = computation.UnitCost,
                ValueDelta = computation.ValueDelta,
                PostingId = postingId
            };
            database.Entry(existingHeader).CurrentValues.SetValues(header);
            database.Entry(existingLine).CurrentValues.SetValues(line);
        }
        else
        {
            header = new StockAdjustment
            {
                Id = adjustmentId,
                TenantId = tenantId,
                LegalEntityId = instruction.LegalEntityId,
                Number = resolvedNumber,
                Status = AdjustmentStatuses.Posted,
                ReasonCode = instruction.ReasonCode,
                EvidenceAttachmentId = instruction.EvidenceAttachmentId,
                ApprovalInstanceId = resolvedApprovalInstanceId,
                ThresholdExceeded = thresholdExceeded,
                QuantityDelta = instruction.QuantityDelta,
                ValueDelta = computation.ValueDelta,
                PostedAt = now,
                Version = 1,
                CreatedAt = now,
                ActorUserId = actorUserId,
                IdempotencyKey = instruction.IdempotencyKey,
                CorrelationId = correlationId
            };
            line = new StockAdjustmentLine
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
                Ownership = instruction.Ownership,
                OwnerPartyId = instruction.OwnerPartyId,
                QuantityDelta = instruction.QuantityDelta,
                Uom = instruction.Uom,
                UnitCost = computation.UnitCost,
                ValueDelta = computation.ValueDelta,
                ReversalOfEntryId = instruction.ReversalOfEntryId,
                PostingId = postingId
            };
            database.StockAdjustments.Add(header);
            database.StockAdjustmentLines.Add(line);
        }

        database.StockLedgerEntries.Add(new StockLedgerEntry
        {
            Id = instruction.LedgerEntryId ?? Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = instruction.LegalEntityId,
            PostingId = postingId,
            ItemId = instruction.ItemId,
            WarehouseId = instruction.WarehouseId,
            StorageLocationId = instruction.StorageLocationId,
            LotId = instruction.LotId,
            SerialId = instruction.SerialId,
            StockStatus = instruction.StockStatus,
            Ownership = instruction.Ownership,
            OwnerPartyId = instruction.OwnerPartyId,
            Quantity = instruction.QuantityDelta,
            UnitCost = computation.UnitCost,
            Value = computation.ValueDelta,
            Currency = currency,
            SourceModule = "Inventory",
            SourceType = "stock_adjustment",
            SourceId = adjustmentId,
            DocumentNumber = resolvedNumber,
            ActorUserId = actorUserId,
            EventId = eventId,
            CorrelationId = correlationId,
            PostedAt = now,
            ReversalOfEntryId = instruction.ReversalOfEntryId
        });

        var posting = new StockPosting
        {
            Id = postingId,
            TenantId = tenantId,
            LegalEntityId = instruction.LegalEntityId,
            Kind = InventoryAccounting.AdjustmentKind,
            DocumentNumber = resolvedNumber,
            SourceModule = "Inventory",
            SourceType = InventoryAccounting.StockAdjustmentDocumentType,
            SourceId = adjustmentId,
            TotalValue = Math.Abs(computation.ValueDelta),
            Currency = currency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = instruction.IdempotencyKey,
            AccountingEventType = string.Equals(instruction.Ownership, StockOwnership.Owned, StringComparison.Ordinal)
                ? InventoryAccounting.AdjustmentEventType(computation.ValueDelta)
                : "",
            AccountingStatus = string.Equals(instruction.Ownership, StockOwnership.Owned, StringComparison.Ordinal)
                ? InventoryAccounting.Pending
                : InventoryAccounting.NotRequired
        };

        var outbox = OutboxWriter<OutboxMessage>.Create(
            tenantId,
            eventId,
            "StockAdjusted",
            new
            {
                eventId,
                tenantId,
                legalEntityId = instruction.LegalEntityId,
                adjustmentId,
                number = resolvedNumber,
                accountingStatus = string.Equals(instruction.Ownership, StockOwnership.Owned, StringComparison.Ordinal)
                    ? InventoryAccounting.Pending
                    : InventoryAccounting.NotRequired,
                instruction.ItemId,
                instruction.WarehouseId,
                instruction.StorageLocationId,
                instruction.LotId,
                instruction.SerialId,
                ownership = instruction.Ownership,
                ownerPartyId = instruction.OwnerPartyId,
                stockStatus = instruction.StockStatus,
                quantityDelta = instruction.QuantityDelta,
                valueDelta = computation.ValueDelta,
                instruction.ReasonCode,
                approvalInstanceId = resolvedApprovalInstanceId,
                occurredAt = now
            },
            now,
            correlationId);

        database.StockPostings.Add(posting);
        OutboxWriter<OutboxMessage>.Add(database, outbox);

        return new AdjustmentOutcome(header, line, posting, outbox);
    }

    private static async Task<AdjustmentComputation> ComputeFifoReversalAsync(
        InventoryDbContext database,
        Guid tenantId,
        AdjustmentInstruction instruction,
        StockLedgerEntry original,
        StockValuation valuation,
        StockBalance balance,
        DateTimeOffset now,
        bool applyFifo,
        CancellationToken cancellationToken)
    {
        var quantity = Math.Abs(original.Quantity);
        var key = new StockKey(
            instruction.ItemId,
            instruction.WarehouseId,
            instruction.StorageLocationId,
            instruction.LotId,
            instruction.SerialId,
            instruction.StockStatus,
            instruction.Ownership,
            instruction.OwnerPartyId);
        decimal valueDelta;
        var ledgerEntryId = instruction.LedgerEntryId;

        if (original.Quantity > 0)
        {
            if (balance.Quantity < quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The reversal exceeds the on-hand quantity of the stock key.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = balance.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var layers = await database.InventoryCostLayers
                .AsTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == instruction.LegalEntityId
                    && x.SourceLedgerEntryId == original.Id
                    && x.RemainingQuantity > 0)
                .OrderBy(x => x.ReceivedAt)
                .ThenBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

            if (applyFifo)
            {
                var allocationLedgerId = ledgerEntryId
                    ?? throw new Rejection(
                        RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                        "The adjustment ledger entry identifier is required for FIFO layers.");
                var allocations = InventoryCostLayers.Consume(
                    database,
                    layers,
                    quantity,
                    tenantId,
                    allocationLedgerId,
                    null,
                    now);
                valueDelta = -ValuationFifo.TotalValue(allocations);
            }
            else
            {
                valueDelta = -ValuationFifo.TotalValue(ValuationFifo.Allocate(layers, quantity));
            }
        }
        else
        {
            var allocations = await database.InventoryCostLayerAllocations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.IssueLedgerEntryId == original.Id)
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

            if (allocations.Count > 0)
            {
                valueDelta = Valuation.RoundValue(allocations.Sum(x => x.Value));

                if (applyFifo)
                {
                    var layerIds = allocations.Select(x => x.LayerId).Distinct().ToList();
                    var layers = await database.InventoryCostLayers
                        .AsTracking()
                        .Where(x => x.TenantId == tenantId
                            && x.LegalEntityId == instruction.LegalEntityId
                            && layerIds.Contains(x.Id))
                        .OrderBy(x => x.Id)
                        .ToListAsync(cancellationToken);

                    foreach (var allocation in allocations)
                    {
                        var layer = layers.FirstOrDefault(x => x.Id == allocation.LayerId)
                            ?? throw new Rejection(
                                RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                                "The original FIFO allocation layer no longer exists.");
                        var restoredQuantity = Amounts.RoundQuantity(layer.RemainingQuantity + allocation.Quantity);
                        var restoredValue = Valuation.RoundValue(layer.RemainingValue + allocation.Value);

                        if (restoredQuantity > layer.OriginalQuantity
                            || restoredValue > layer.OriginalValue + 0.0001m)
                        {
                            throw new Rejection(
                                RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                                "The original FIFO allocation no longer fits its cost layer.");
                        }

                        var updatedLayer = layer with
                        {
                            RemainingQuantity = restoredQuantity,
                            RemainingValue = Math.Min(restoredValue, layer.OriginalValue),
                            Version = layer.Version + 1
                        };
                        database.Entry(layer).CurrentValues.SetValues(updatedLayer);
                        var index = layers.FindIndex(x => x.Id == layer.Id);
                        layers[index] = updatedLayer;
                    }
                }
            }
            else
            {
                valueDelta = -original.Value;

                if (applyFifo)
                {
                    var allocationLedgerId = ledgerEntryId
                        ?? throw new Rejection(
                            RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                            "The adjustment ledger entry identifier is required for FIFO layers.");
                    InventoryCostLayers.AddReceipt(
                        database,
                        tenantId,
                        instruction.LegalEntityId,
                        key,
                        quantity,
                        valueDelta,
                        allocationLedgerId,
                        1,
                        now,
                        now);
                }
            }
        }

        var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + (original.Quantity > 0 ? -quantity : quantity));
        var valueAfter = quantityAfter == 0
            ? 0
            : Math.Max(0, Valuation.RoundValue(valuation.Value + valueDelta));
        var updatedValuation = valuation with
        {
            Quantity = quantityAfter,
            Value = valueAfter,
            AverageCost = quantityAfter == 0 ? 0 : ValuationFifo.UnitCost(quantityAfter, valueAfter),
            Version = valuation.Version + 1,
            UpdatedAt = now
        };
        var displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
        var remaining = Amounts.RoundQuantity(balance.Quantity + (original.Quantity > 0 ? -quantity : quantity));
        var updated = balance with
        {
            Quantity = remaining,
            Value = remaining == 0
                ? 0
                : Math.Max(0, Valuation.RoundValue(balance.Value + valueDelta)),
            AverageCost = remaining == 0 ? 0 : displayAverage,
            Version = balance.Version + 1
        };
        var threshold = Math.Abs(balance.Value) * AdjustmentStatuses.ApprovalRatio;
        var requiresApproval = valueDelta != 0m && Math.Abs(valueDelta) > threshold;
        var unitCost = ValuationFifo.UnitCost(quantity, Math.Abs(valueDelta));

        return new AdjustmentComputation(
            unitCost,
            valueDelta,
            displayAverage,
            requiresApproval,
            updatedValuation,
            updated);
    }

    private static async Task<AdjustmentComputation> ComputeFifoAsync(
        InventoryDbContext database,
        Guid tenantId,
        AdjustmentInstruction instruction,
        StockValuation valuation,
        StockBalance balance,
        DateTimeOffset now,
        bool applyFifo,
        CancellationToken cancellationToken)
    {
        var quantity = Math.Abs(instruction.QuantityDelta);
        var key = new StockKey(
            instruction.ItemId,
            instruction.WarehouseId,
            instruction.StorageLocationId,
            instruction.LotId,
            instruction.SerialId,
            instruction.StockStatus,
            instruction.Ownership,
            instruction.OwnerPartyId);
        var displayAverage = InventoryValuations.DisplayAverage(valuation);
        StockValuation? updatedValuation;
        StockBalance updated;
        decimal unitCost;
        decimal valueDelta;

        if (instruction.QuantityDelta > 0)
        {
            unitCost = instruction.ExplicitUnitCost ?? InventoryValuations.CurrentUnitCost(valuation);
            valueDelta = ValuationFifo.ReceiptValue(quantity, unitCost, 0m);
            var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + quantity);
            var valueAfter = Valuation.RoundValue(valuation.Value + valueDelta);
            updatedValuation = valuation with
            {
                Quantity = quantityAfter,
                Value = valueAfter,
                AverageCost = quantityAfter == 0 ? 0 : ValuationFifo.UnitCost(quantityAfter, valueAfter),
                Version = valuation.Version + 1,
                UpdatedAt = now
            };
            displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
            updated = balance with
            {
                Quantity = Amounts.RoundQuantity(balance.Quantity + quantity),
                Value = Valuation.RoundValue(balance.Value + valueDelta),
                AverageCost = displayAverage,
                Version = balance.Version + 1
            };

            if (applyFifo)
            {
                var ledgerEntryId = instruction.LedgerEntryId
                    ?? throw new Rejection(
                        RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                        "The adjustment ledger entry identifier is required for FIFO layers.");
                InventoryCostLayers.AddReceipt(
                    database,
                    tenantId,
                    instruction.LegalEntityId,
                    key,
                    quantity,
                    valueDelta,
                    ledgerEntryId,
                    1,
                    now,
                    now);
            }
        }
        else
        {
            if (balance.Quantity < quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The adjustment exceeds the on-hand quantity of the stock key.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = balance.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (valuation.Quantity < quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The adjustment exceeds the legal-entity quantity.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = valuation.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var layers = await InventoryCostLayers.LoadAsync(
                database,
                tenantId,
                instruction.LegalEntityId,
                key,
                cancellationToken);
            decimal issueValue;

            if (applyFifo)
            {
                var ledgerEntryId = instruction.LedgerEntryId
                    ?? throw new Rejection(
                        RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                        "The adjustment ledger entry identifier is required for FIFO layers.");
                var allocations = InventoryCostLayers.Consume(
                    database,
                    layers,
                    quantity,
                    tenantId,
                    ledgerEntryId,
                    1,
                    now);
                issueValue = ValuationFifo.TotalValue(allocations);
            }
            else
            {
                issueValue = ValuationFifo.TotalValue(ValuationFifo.Allocate(layers, quantity));
            }

            unitCost = ValuationFifo.UnitCost(quantity, issueValue);
            valueDelta = -issueValue;
            var quantityAfter = Amounts.RoundQuantity(valuation.Quantity - quantity);
            var valueAfter = quantityAfter == 0
                ? 0
                : Math.Max(0, Valuation.RoundValue(valuation.Value - issueValue));
            updatedValuation = valuation with
            {
                Quantity = quantityAfter,
                Value = valueAfter,
                AverageCost = quantityAfter == 0 ? 0 : ValuationFifo.UnitCost(quantityAfter, valueAfter),
                Version = valuation.Version + 1,
                UpdatedAt = now
            };
            displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
            var remaining = Amounts.RoundQuantity(balance.Quantity - quantity);
            updated = balance with
            {
                Quantity = remaining,
                Value = remaining == 0
                    ? 0
                    : Math.Max(0, Valuation.RoundValue(balance.Value - issueValue)),
                AverageCost = remaining == 0 ? 0 : displayAverage,
                Version = balance.Version + 1
            };
        }

        var threshold = Math.Abs(balance.Value) * AdjustmentStatuses.ApprovalRatio;
        var requiresApproval = valueDelta != 0m && Math.Abs(valueDelta) > threshold;

        return new AdjustmentComputation(
            unitCost,
            valueDelta,
            displayAverage,
            requiresApproval,
            updatedValuation,
            updated);
    }

    private static AdjustmentComputation ComputeReversal(
        AdjustmentInstruction instruction,
        StockLedgerEntry original,
        StockValuation valuation,
        StockBalance balance,
        DateTimeOffset now)
    {
        var quantityDelta = -original.Quantity;
        var valueDelta = -original.Value;
        var affectsValuation = !string.Equals(instruction.StockStatus, StockStatuses.InTransit, StringComparison.Ordinal)
            && !string.Equals(instruction.StockStatus, StockStatuses.Scrap, StringComparison.Ordinal);

        if (quantityDelta < 0)
        {
            var required = -quantityDelta;

            if (balance.Quantity < required)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The reversal exceeds the on-hand quantity of the stock key.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = balance.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = required.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (affectsValuation && valuation.Quantity < required)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The reversal exceeds the legal-entity quantity.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = valuation.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = required.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }
        }

        StockValuation? updatedValuation = null;
        var displayAverage = InventoryValuations.DisplayAverage(valuation);

        if (affectsValuation)
        {
            var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + quantityDelta);
            var average = quantityAfter == 0
                ? 0
                : quantityDelta > 0
                    ? Valuation.MovingAverage(valuation.Quantity, valuation.Value, quantityDelta, valueDelta)
                    : original.UnitCost;
            updatedValuation = valuation with
            {
                Quantity = quantityAfter,
                Value = quantityAfter == 0 ? 0 : Valuation.RoundValue(valuation.Value + valueDelta),
                AverageCost = average,
                Version = valuation.Version + 1,
                UpdatedAt = now
            };
            displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
        }

        var remaining = Amounts.RoundQuantity(balance.Quantity + quantityDelta);
        var updated = balance with
        {
            Quantity = remaining,
            Value = remaining == 0 ? 0 : Math.Max(0, Valuation.RoundValue(balance.Value + valueDelta)),
            AverageCost = remaining == 0 ? 0 : displayAverage,
            Version = balance.Version + 1
        };

        var threshold = Math.Abs(balance.Value) * AdjustmentStatuses.ApprovalRatio;
        var requiresApproval = valueDelta != 0m && Math.Abs(valueDelta) > threshold;

        return new AdjustmentComputation(
            original.UnitCost,
            valueDelta,
            displayAverage,
            requiresApproval,
            updatedValuation,
            updated);
    }

    private static async Task<AdjustmentComputation> ComputeStandardAsync(
        InventoryDbContext database,
        Guid tenantId,
        AdjustmentInstruction instruction,
        StockValuation valuation,
        StockBalance balance,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var costs = await InventoryStandardCosts.RequireAsync(
            database,
            tenantId,
            instruction.LegalEntityId,
            [instruction.ItemId],
            cancellationToken);
        var unitCost = costs[instruction.ItemId];
        var quantity = Math.Abs(instruction.QuantityDelta);
        var displayAverage = InventoryValuations.DisplayAverage(valuation);
        StockValuation? updatedValuation;
        StockBalance updated;
        decimal valueDelta;

        if (instruction.QuantityDelta > 0)
        {
            valueDelta = Valuation.ReceiptValue(quantity, unitCost);
            var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + quantity);
            updatedValuation = valuation with
            {
                Quantity = quantityAfter,
                Value = Valuation.RoundValue(valuation.Value + valueDelta),
                AverageCost = quantityAfter == 0 ? 0 : unitCost,
                Version = valuation.Version + 1,
                UpdatedAt = now
            };
            displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
            updated = balance with
            {
                Quantity = Amounts.RoundQuantity(balance.Quantity + quantity),
                Value = Valuation.RoundValue(balance.Value + valueDelta),
                AverageCost = displayAverage,
                Version = balance.Version + 1
            };
        }
        else
        {
            if (balance.Quantity < quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The adjustment exceeds the on-hand quantity of the stock key.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = balance.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (valuation.Quantity < quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The adjustment exceeds the legal-entity quantity.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = valuation.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var quantityAfter = Amounts.RoundQuantity(valuation.Quantity - quantity);
            valueDelta = -(quantityAfter == 0 ? valuation.Value : Valuation.IssueValue(quantity, unitCost));
            updatedValuation = valuation with
            {
                Quantity = quantityAfter,
                Value = quantityAfter == 0
                    ? 0
                    : Math.Max(0m, Valuation.RoundValue(valuation.Value + valueDelta)),
                AverageCost = quantityAfter == 0 ? 0 : unitCost,
                Version = valuation.Version + 1,
                UpdatedAt = now
            };
            displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
            var remaining = Amounts.RoundQuantity(balance.Quantity - quantity);
            updated = balance with
            {
                Quantity = remaining,
                Value = remaining == 0
                    ? 0
                    : Math.Max(0m, Valuation.RoundValue(balance.Value + valueDelta)),
                AverageCost = remaining == 0 ? 0 : displayAverage,
                Version = balance.Version + 1
            };
        }

        var threshold = Math.Abs(balance.Value) * AdjustmentStatuses.ApprovalRatio;
        var requiresApproval = valueDelta != 0m && Math.Abs(valueDelta) > threshold;

        return new AdjustmentComputation(
            unitCost,
            valueDelta,
            displayAverage,
            requiresApproval,
            updatedValuation,
            updated);
    }

    private static AdjustmentComputation Compute(
        AdjustmentInstruction instruction,
        StockValuation valuation,
        StockBalance balance,
        DateTimeOffset now)
    {
        var unitCost = instruction.QuantityDelta > 0 && instruction.ExplicitUnitCost is { } explicitCost
            ? explicitCost
            : InventoryValuations.CurrentUnitCost(valuation);
        var quantity = Math.Abs(instruction.QuantityDelta);
        var affectsValuation = !string.Equals(instruction.StockStatus, StockStatuses.InTransit, StringComparison.Ordinal)
            && !string.Equals(instruction.StockStatus, StockStatuses.Scrap, StringComparison.Ordinal);
        var displayAverage = InventoryValuations.DisplayAverage(valuation);
        decimal valueDelta;
        StockValuation? updatedValuation = null;
        StockBalance updated;

        if (instruction.QuantityDelta > 0)
        {
            valueDelta = Valuation.ReceiptValue(quantity, unitCost);

            if (affectsValuation)
            {
                var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + quantity);
                var average = Valuation.MovingAverage(valuation.Quantity, valuation.Value, quantity, valueDelta);
                updatedValuation = valuation with
                {
                    Quantity = quantityAfter,
                    Value = Valuation.RoundValue(valuation.Value + valueDelta),
                    AverageCost = average,
                    Version = valuation.Version + 1,
                    UpdatedAt = now
                };
                displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
            }

            updated = balance with
            {
                Quantity = Amounts.RoundQuantity(balance.Quantity + quantity),
                Value = Valuation.RoundValue(balance.Value + valueDelta),
                AverageCost = displayAverage,
                Version = balance.Version + 1
            };
        }
        else
        {
            if (balance.Quantity < quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The adjustment exceeds the on-hand quantity of the stock key.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = balance.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (affectsValuation && valuation.Quantity < quantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The adjustment exceeds the legal-entity quantity.",
                    new Dictionary<string, string>
                    {
                        ["onHand"] = valuation.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            valueDelta = -(affectsValuation && valuation.Quantity == quantity
                ? valuation.Value
                : Valuation.IssueValue(quantity, unitCost));

            if (affectsValuation)
            {
                var quantityAfter = Amounts.RoundQuantity(valuation.Quantity - quantity);
                updatedValuation = valuation with
                {
                    Quantity = quantityAfter,
                    Value = quantityAfter == 0 ? 0 : Valuation.RoundValue(valuation.Value + valueDelta),
                    AverageCost = quantityAfter == 0 ? 0 : unitCost,
                    Version = valuation.Version + 1,
                    UpdatedAt = now
                };
                displayAverage = InventoryValuations.DisplayAverage(updatedValuation);
            }

            var remaining = Amounts.RoundQuantity(balance.Quantity - quantity);
            updated = balance with
            {
                Quantity = remaining,
                Value = Math.Max(0, Valuation.RoundValue(balance.Value + valueDelta)),
                AverageCost = remaining == 0 ? 0 : displayAverage,
                Version = balance.Version + 1
            };
        }

        var threshold = Math.Abs(balance.Value) * AdjustmentStatuses.ApprovalRatio;
        var requiresApproval = valueDelta != 0m && Math.Abs(valueDelta) > threshold;

        return new AdjustmentComputation(
            unitCost,
            valueDelta,
            displayAverage,
            requiresApproval,
            updatedValuation,
            updated);
    }
}
