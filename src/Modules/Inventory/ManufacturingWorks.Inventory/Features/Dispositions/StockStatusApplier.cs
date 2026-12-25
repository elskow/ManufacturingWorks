using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class StockStatusApplier(
    InventoryDbContext database,
    IItemCatalog items,
    ILegalEntityDirectory legalEntities,
    IWarehouseDirectory warehouseDirectory,
    IBusinessPartnerDirectory businessPartners,
    IAccountingPosting accounting,
    IQualityReferenceReader qualityReferences,
    IHttpContextAccessor httpContextAccessor,
    IAuditTrail auditTrail,
    IUomConverter uomConverter) : IStockStatusApplier
{
    internal const string Kind = "stock_disposition";

    internal sealed record DispositionResult(StockDisposition Header, List<StockDispositionLine> Lines, string Currency);

    public async Task<StockDispositionReference> ApplyDisposition(DispositionRequest request, CancellationToken cancellationToken)
    {
        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var inspectionId = request.InspectionId is { } requestedInspection && requestedInspection != Guid.Empty
            ? requestedInspection
            : (Guid?)null;
        var nonconformanceId = request.NonconformanceId is { } requestedNonconformance && requestedNonconformance != Guid.Empty
            ? requestedNonconformance
            : (Guid?)null;

        if (inspectionId is null && nonconformanceId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                "A disposition requires an inspection or nonconformance reference.",
                new Dictionary<string, string>
                {
                    ["inspectionId"] = "Required when nonconformanceId is absent.",
                    ["nonconformanceId"] = "Required when inspectionId is absent."
                });
        }

        var qualityReference = inspectionId ?? nonconformanceId!.Value;
        var reference = qualityReference.ToString();
        var result = await ApplyCoreAsync(
            tenantId,
            actorUserId,
            correlationId,
            request.LegalEntityId,
            inspectionId,
            nonconformanceId,
            reference,
            request.Lines,
            request.IdempotencyKey,
            cancellationToken);

        return Reference(result);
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
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > Limits.IdempotencyKeyMaxLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"An idempotency key is required and may not exceed {Limits.IdempotencyKeyMaxLength} characters.",
                new Dictionary<string, string> { ["IdempotencyKey"] = $"Required, at most {Limits.IdempotencyKeyMaxLength} characters." });
        }

        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 64)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                "A disposition reference is required and may not exceed 64 characters.",
                new Dictionary<string, string> { ["dispositionRef"] = "Required, at most 64 characters." });
        }

        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (lines is null || lines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_POSTING_EMPTY,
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
        var useFifo = InventoryValuationMethods.IsFifo(await InventorySettingLookup.ValuationMethodAsync(
            database,
            tenantId,
            legalEntityId,
            cancellationToken));

        var dispositionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var snapshots = await InventoryItems.SnapshotsAsync(items, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var settings = await InventoryItems.SettingsAsync(items, tenantId, lines.Select(x => x.ItemId), legalEntityId, cancellationToken);
        var lots = await InventoryItems.LotsAsync(database, tenantId, lines.Select(x => x.LotId), cancellationToken);
        var serials = await InventoryItems.SerialsAsync(database, tenantId, lines.Select(x => x.SerialId), cancellationToken);

        var resolved = new List<ResolvedDispositionLine>(lines.Count);
        var resolvedLocations = new Dictionary<(Guid WarehouseId, Guid? StorageLocationId), Guid>();

        foreach (var line in lines)
        {
            Format.EnsureIdentifier(line.ItemId, "itemId");
            Format.EnsureIdentifier(line.WarehouseId, "warehouseId");

            var item = snapshots[line.ItemId];

            if (!settings.TryGetValue(line.ItemId, out var company))
            {
                company = await items.GetCompanySettings(tenantId, line.ItemId, legalEntityId, cancellationToken);
            }

            InventoryItems.EnsureStockManaged(item, company);
            var target = StockStatusTransitions.EnsureKnown(line.TargetStatus);
            var (ownership, ownerPartyId) = await StockOwnership.ResolveAsync(
                businessPartners,
                tenantId,
                line.Ownership,
                line.OwnerPartyId,
                cancellationToken);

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
                    "A disposition line requires a positive quantity.",
                    new Dictionary<string, string> { ["quantity"] = quantity.ToString(CultureInfo.InvariantCulture) });
            }

            if (item.Tracking.LotTracked && line.LotId is null)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_REQUIRED,
                    $"The item {item.Code} requires a lot.",
                    new Dictionary<string, string> { ["lotId"] = "Required for a lot-tracked item." });
            }

            if (item.Tracking.SerialTracked && line.SerialId is null)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                    $"The item {item.Code} requires a serial number.",
                    new Dictionary<string, string> { ["serialId"] = "Required for a serial-tracked item." });
            }

            if (item.Tracking.SerialTracked && quantity != 1m)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_QUANTITY_INVALID,
                    "A serial-tracked line carries a quantity of exactly one.",
                    new Dictionary<string, string> { ["quantity"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture) });
            }

            var lot = line.LotId is { } lotId ? lots.GetValueOrDefault(lotId) : null;
            var serial = line.SerialId is { } serialId ? serials.GetValueOrDefault(serialId) : null;

            if (line.LotId is not null && lot is null)
            {
                throw new Rejection(RejectionCodes.INVENTORY_LOT_NOT_FOUND, "No lot matches the identifier.");
            }

            if (line.SerialId is not null && serial is null)
            {
                throw new Rejection(RejectionCodes.INVENTORY_SERIAL_NOT_FOUND, "No serial number matches the identifier.");
            }

            if (lot is not null && lot.ItemId != line.ItemId)
            {
                throw new Rejection(RejectionCodes.INVENTORY_LOT_ITEM_MISMATCH, "The lot belongs to another item.");
            }

            if (serial is not null && serial.ItemId != line.ItemId)
            {
                throw new Rejection(RejectionCodes.INVENTORY_SERIAL_ITEM_MISMATCH, "The serial number belongs to another item.");
            }

            if (serial is not null && lot is not null && serial.LotId is not null && serial.LotId != lot.Id)
            {
                throw new Rejection(RejectionCodes.INVENTORY_SERIAL_LOT_MISMATCH, "The serial number belongs to another lot.");
            }

            if (string.Equals(target, StockStatuses.Available, StringComparison.Ordinal))
            {
                InventoryItems.EnsureLotNotExpired(item, lot, now);
            }

            var locationKey = (
                line.WarehouseId,
                line.StorageLocationId != Guid.Empty
                    ? line.StorageLocationId
                    : (Guid?)null);

            if (!resolvedLocations.TryGetValue(locationKey, out var storageLocationId))
            {
                storageLocationId = await InventoryLocations.ResolveAsync(
                    warehouseDirectory,
                    legalEntityId,
                    line.WarehouseId,
                    locationKey.Item2,
                    cancellationToken);
                resolvedLocations[locationKey] = storageLocationId;
            }

            resolved.Add(new ResolvedDispositionLine(
                line.ItemId,
                line.WarehouseId,
                storageLocationId,
                line.LotId,
                line.SerialId,
                quantity,
                item.BaseUom,
                target,
                ownership,
                ownerPartyId));
        }

        var hasQualityReference = inspectionId is not null || nonconformanceId is not null;

        if (!hasQualityReference && Guid.TryParse(reference, out var candidateReference))
        {
            var first = resolved[0];

            var expectedCurrentStatus = StockStatusTransitions.ExpectedCurrentStatus(first.TargetStatus);

            if (await qualityReferences.VerifyDisposition(
                    new QualityDispositionReference(
                        legalEntityId,
                        candidateReference,
                        null,
                        first.ItemId,
                        first.LotId,
                        first.Quantity,
                        first.TargetStatus,
                        expectedCurrentStatus),
                    cancellationToken))
            {
                inspectionId = candidateReference;
                hasQualityReference = true;
            }
            else if (await qualityReferences.VerifyDisposition(
                         new QualityDispositionReference(
                             legalEntityId,
                             null,
                             candidateReference,
                             first.ItemId,
                             first.LotId,
                             first.Quantity,
                             first.TargetStatus,
                             expectedCurrentStatus),
                         cancellationToken))
            {
                nonconformanceId = candidateReference;
                hasQualityReference = true;
            }
        }

        if (hasQualityReference)
        {
            foreach (var line in resolved)
            {
                var expectedCurrentStatus = StockStatusTransitions.ExpectedCurrentStatus(line.TargetStatus);
                var verified = await qualityReferences.VerifyDisposition(
                    new QualityDispositionReference(
                        legalEntityId,
                        inspectionId,
                        nonconformanceId,
                        line.ItemId,
                        line.LotId,
                        line.Quantity,
                        line.TargetStatus,
                        expectedCurrentStatus),
                    cancellationToken);

                if (!verified)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                        "The disposition reference is not a valid Quality inspection or nonconformance for the affected stock.",
                        new Dictionary<string, string>
                        {
                            ["inspectionId"] = inspectionId?.ToString() ?? "",
                            ["nonconformanceId"] = nonconformanceId?.ToString() ?? ""
                        });
                }
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = Kind,
            IdempotencyKey = idempotencyKey,
            PostingId = dispositionId,
            CreatedAt = now
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);

            return await LoadByKeyAsync(tenantId, idempotencyKey, cancellationToken)
                ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The disposition key exists without its disposition.");
        }

        var valuationKeys = resolved
            .Select(x => new ValuationKey(x.ItemId, x.Ownership, x.OwnerPartyId))
            .Distinct()
            .ToList();
        var lockedValuations = await InventoryValuations.LockManyAsync(
            database,
            tenantId,
            legalEntityId,
            valuationKeys,
            now,
            cancellationToken);
        var valuations = new Dictionary<ValuationKey, StockValuation>(lockedValuations);
        var postingId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var entries = new List<StockLedgerEntry>(resolved.Count * 2);
        var linesOut = new List<StockDispositionLine>(resolved.Count);
        var scrapValue = 0m;
        var hasAccountingScrap = false;
        var qualitySource = inspectionId is not null || nonconformanceId is not null;
        var sourceModule = qualitySource ? "Quality" : "Inventory";
        var sourceType = inspectionId is not null
            ? "inspection"
            : nonconformanceId is not null
                ? "nonconformance"
                : "stock_disposition";
        var sourceId = inspectionId ?? nonconformanceId ?? dispositionId;

        foreach (var group in resolved
                     .GroupBy(x => new
                     {
                         x.ItemId,
                         x.WarehouseId,
                         x.StorageLocationId,
                         x.LotId,
                         x.SerialId,
                         x.Ownership,
                         x.OwnerPartyId
                     })
                     .OrderBy(x => x.Key.ItemId)
                     .ThenBy(x => x.Key.WarehouseId)
                     .ThenBy(x => x.Key.StorageLocationId)
                     .ThenBy(x => x.Key.LotId?.ToString("N") ?? "", StringComparer.Ordinal)
                     .ThenBy(x => x.Key.SerialId?.ToString("N") ?? "", StringComparer.Ordinal)
                     .ThenBy(x => x.Key.Ownership, StringComparer.Ordinal)
                     .ThenBy(x => x.Key.OwnerPartyId?.ToString("N") ?? "", StringComparer.Ordinal))
        {
            foreach (var line in group)
            {
                var targetKey = new StockKey(line.ItemId, line.WarehouseId, line.StorageLocationId, line.LotId, line.SerialId, line.TargetStatus, line.Ownership, line.OwnerPartyId);
                await InventoryBalances.UpsertAsync(database, tenantId, legalEntityId, targetKey, cancellationToken);
            }

            var sample = group.First();
            var lockKey = new StockKey(sample.ItemId, sample.WarehouseId, sample.StorageLocationId, sample.LotId, sample.SerialId, sample.TargetStatus, sample.Ownership, sample.OwnerPartyId);
            var rows = await InventoryBalances.LockStatusGroupAsync(
                database,
                tenantId,
                legalEntityId,
                lockKey,
                cancellationToken);

            foreach (var line in group)
            {
                var matching = rows
                    .Where(x => x.StorageLocationId == line.StorageLocationId
                        && x.SerialId == line.SerialId)
                    .ToList();
                var allowedRows = matching
                    .Where(x => !string.Equals(x.StockStatus, line.TargetStatus, StringComparison.Ordinal)
                        && StockStatusTransitions.IsAllowed(x.StockStatus, line.TargetStatus))
                    .ToList();

                if (allowedRows.Count == 0)
                {
                    if (matching.Any(x => x.StockStatus != line.TargetStatus && x.Quantity > 0))
                    {
                        var actualSourceStatus = matching.First(x => x.StockStatus != line.TargetStatus && x.Quantity > 0).StockStatus;
                        StockStatusTransitions.EnsureAllowed(actualSourceStatus, line.TargetStatus);
                    }

                    if (matching.Any(x => x.StockStatus == line.TargetStatus && x.Quantity > 0))
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_STATUS_TRANSITION_INVALID,
                            $"The transition from {line.TargetStatus} to {line.TargetStatus} is not permitted.",
                            new Dictionary<string, string> { ["from"] = line.TargetStatus, ["to"] = line.TargetStatus });
                    }

                    throw new Rejection(
                        RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                        "The disposition exceeds the on-hand quantity of the stock key.",
                        new Dictionary<string, string>
                        {
                            ["onHand"] = "0.000000",
                            ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                        });
                }

                var candidates = allowedRows
                    .Where(x => x.Quantity >= line.Quantity)
                    .ToList();

                if (candidates.Count == 0)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                        "The disposition exceeds the on-hand quantity of the stock key.",
                        new Dictionary<string, string>
                        {
                            ["onHand"] = allowedRows.Max(x => x.Quantity).ToString("0.000000", CultureInfo.InvariantCulture),
                            ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                        });
                }

                if (!hasQualityReference)
                {
                    candidates = candidates
                        .Where(x => !StockStatusTransitions.RequiresVerifiedReference(x.StockStatus, line.TargetStatus))
                        .ToList();

                    if (candidates.Count == 0)
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                            "Releasing quality-held or blocked stock to available requires a valid Quality inspection or nonconformance reference.",
                            new Dictionary<string, string>
                            {
                                ["inspectionId"] = "Required when releasing quality-held or blocked stock.",
                                ["nonconformanceId"] = "Required when releasing quality-held or blocked stock."
                            });
                    }
                }

                var source = hasQualityReference
                    ? candidates.FirstOrDefault(x => string.Equals(x.StockStatus, StockStatuses.QualityHold, StringComparison.Ordinal))
                        ?? candidates.OrderByDescending(x => x.Quantity).ThenBy(x => x.StockStatus, StringComparer.Ordinal).First()
                    : candidates.OrderByDescending(x => x.Quantity).ThenBy(x => x.StockStatus, StringComparer.Ordinal).First();
                var sourceStatus = source.StockStatus;
                var sourceKey = new StockKey(line.ItemId, line.WarehouseId, line.StorageLocationId, line.LotId, line.SerialId, sourceStatus, line.Ownership, line.OwnerPartyId);
                var targetKey = new StockKey(line.ItemId, line.WarehouseId, line.StorageLocationId, line.LotId, line.SerialId, line.TargetStatus, line.Ownership, line.OwnerPartyId);
                var target = InventoryBalances.Find(rows, targetKey)
                    ?? throw new Rejection(RejectionCodes.INVENTORY_CONCURRENCY_CONFLICT, "The target balance row could not be locked.");
                var sourceEntryId = Guid.NewGuid();
                var targetEntryId = Guid.NewGuid();
                var valuationKey = new ValuationKey(line.ItemId, line.Ownership, line.OwnerPartyId);
                var valuation = valuations[valuationKey];
                var currentUnitCost = InventoryValuations.CurrentUnitCost(valuation);
                var targetIsScrap = string.Equals(line.TargetStatus, StockStatuses.Scrap, StringComparison.Ordinal);
                var sourceIsTransit = string.Equals(sourceStatus, StockStatuses.InTransit, StringComparison.Ordinal);
                var transfersAtCost = !targetIsScrap && !sourceIsTransit;
                var scrapQuantityAfter = targetIsScrap
                    ? Amounts.RoundQuantity(valuation.Quantity - line.Quantity)
                    : 0;
                decimal value;
                decimal unitCost;
                IReadOnlyList<FifoAllocation>? fifoAllocations = null;

                if (useFifo)
                {
                    if (!sourceIsTransit && (transfersAtCost || targetIsScrap))
                    {
                        var layers = await InventoryCostLayers.LoadAsync(
                            database,
                            tenantId,
                            legalEntityId,
                            sourceKey,
                            cancellationToken);
                        fifoAllocations = InventoryCostLayers.Consume(
                            database,
                            layers,
                            line.Quantity,
                            tenantId,
                            sourceEntryId,
                            null,
                            now);
                        value = ValuationFifo.TotalValue(fifoAllocations);
                        unitCost = ValuationFifo.UnitCost(line.Quantity, value);
                    }
                    else
                    {
                        value = Valuation.IssueValue(line.Quantity, currentUnitCost);
                        unitCost = currentUnitCost;
                    }
                }
                else
                {
                    value = targetIsScrap && scrapQuantityAfter == 0
                        ? valuation.Value
                        : transfersAtCost
                            ? line.Quantity == source.Quantity
                                ? source.Value
                                : Valuation.RoundValue(source.Value * line.Quantity / source.Quantity)
                            : Valuation.IssueValue(line.Quantity, currentUnitCost);
                    unitCost = transfersAtCost
                        ? Valuation.UnitCost(line.Quantity, value)
                        : currentUnitCost;
                }

                if (targetIsScrap)
                {
                    if (valuation.Quantity < line.Quantity)
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                            "The scrap quantity exceeds the legal-entity quantity.",
                            new Dictionary<string, string>
                            {
                                ["itemId"] = line.ItemId.ToString(),
                                ["onHand"] = valuation.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                                ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                            });
                    }

                    if (string.Equals(line.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
                    {
                        hasAccountingScrap = true;
                        scrapValue += value;
                    }
                    var scrapValueAfter = scrapQuantityAfter == 0
                        ? 0
                        : Math.Max(0, Valuation.RoundValue(valuation.Value - value));
                    valuations[valuationKey] = valuation with
                    {
                        Quantity = scrapQuantityAfter,
                        Value = scrapValueAfter,
                        AverageCost = scrapQuantityAfter == 0
                            ? 0
                            : useFifo
                                ? ValuationFifo.UnitCost(scrapQuantityAfter, scrapValueAfter)
                                : currentUnitCost,
                        Version = valuation.Version + 1,
                        UpdatedAt = now
                    };
                }
                else if (sourceIsTransit)
                {
                    var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + line.Quantity);
                    var valueAfter = Valuation.RoundValue(valuation.Value + value);
                    valuations[valuationKey] = valuation with
                    {
                        Quantity = quantityAfter,
                        Value = valueAfter,
                        AverageCost = useFifo
                            ? ValuationFifo.UnitCost(quantityAfter, valueAfter)
                            : Valuation.MovingAverage(
                                valuation.Quantity,
                                valuation.Value,
                                line.Quantity,
                                value),
                        Version = valuation.Version + 1,
                        UpdatedAt = now
                    };
                }

                var currentValuation = valuations[valuationKey];
                var displayAverage = currentValuation.Quantity == 0 ? 0 : currentValuation.AverageCost;
                var updatedSource = source with
                {
                    Quantity = Amounts.RoundQuantity(source.Quantity - line.Quantity),
                    Value = Valuation.RoundValue(source.Value - value),
                    AverageCost = source.Quantity == line.Quantity ? 0 : displayAverage,
                    Version = source.Version + 1
                };
                var updatedTarget = target with
                {
                    Quantity = Amounts.RoundQuantity(target.Quantity + line.Quantity),
                    Value = targetIsScrap ? 0m : Valuation.RoundValue(target.Value + value),
                    AverageCost = targetIsScrap ? 0m : displayAverage,
                    Version = target.Version + 1
                };

                InventoryBalances.Set(database, source, updatedSource);
                InventoryBalances.Set(database, target, updatedTarget);
                Replace(rows, updatedSource);
                Replace(rows, updatedTarget);

                if (useFifo && !targetIsScrap)
                {
                    if (fifoAllocations is not null)
                    {
                        var lineNumber = 1;

                        foreach (var allocation in fifoAllocations)
                        {
                            InventoryCostLayers.AddReceipt(
                                database,
                                tenantId,
                                legalEntityId,
                                targetKey,
                                allocation.Quantity,
                                allocation.Value,
                                targetEntryId,
                                lineNumber++,
                                allocation.ReceivedAt,
                                allocation.CreatedAt);
                        }
                    }
                    else
                    {
                        InventoryCostLayers.AddReceipt(
                            database,
                            tenantId,
                            legalEntityId,
                            targetKey,
                            line.Quantity,
                            value,
                            targetEntryId,
                            1,
                            now,
                            now);
                    }
                }

                entries.Add(Entry(tenantId, legalEntityId, postingId, dispositionId, reference, line,
                    sourceModule, sourceType, sourceId,
                    sourceStatus, -line.Quantity, unitCost, -value, entity.BaseCurrency,
                    actorUserId, eventId, correlationId, now, sourceEntryId));
                entries.Add(Entry(tenantId, legalEntityId, postingId, dispositionId, reference, line,
                    sourceModule, sourceType, sourceId,
                    line.TargetStatus,
                    line.Quantity,
                    targetIsScrap ? 0m : unitCost,
                    targetIsScrap ? 0m : value,
                    entity.BaseCurrency,
                    actorUserId,
                    eventId,
                    correlationId,
                    now,
                    targetEntryId));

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
                    PriorStatus = sourceStatus,
                    NewStatus = line.TargetStatus,
                    Ownership = line.Ownership,
                    OwnerPartyId = line.OwnerPartyId,
                    PostingId = postingId
                });
            }
        }

        var beforeValuations = lockedValuations.ToDictionary(x => x.Key, x => x.Value with { });
        InventoryValuations.Commit(database, lockedValuations, valuations);

        foreach (var (valuationKey, updatedValuation) in valuations)
        {
            InventoryValuations.EnqueueChanged(
                database,
                tenantId,
                beforeValuations[valuationKey],
                updatedValuation,
                reference,
                now,
                correlationId);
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
            CorrelationId = correlationId
        };

        database.StockDispositions.Add(header);
        database.StockDispositionLines.AddRange(linesOut);
        database.StockLedgerEntries.AddRange(entries);
        var stockPosting = new StockPosting
        {
            Id = postingId,
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            Kind = "stock_disposition",
            DocumentNumber = reference,
            SourceModule = "Inventory",
            SourceType = "stock_disposition",
            SourceId = dispositionId,
            TotalValue = hasAccountingScrap
                ? scrapValue
                : entries.Where(x => x.Quantity > 0 && string.Equals(x.Ownership, StockOwnership.Owned, StringComparison.Ordinal)).Sum(x => x.Value),
            Currency = entity.BaseCurrency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = idempotencyKey,
            AccountingEventType = hasAccountingScrap ? InventoryAccounting.Scrap : "",
            AccountingStatus = hasAccountingScrap ? InventoryAccounting.Pending : InventoryAccounting.NotRequired
        };

        database.StockPostings.Add(stockPosting);

        var outbox = Outbox.Create(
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
                accountingStatus = hasAccountingScrap ? InventoryAccounting.Pending : InventoryAccounting.NotRequired,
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
                    x.Ownership,
                    x.OwnerPartyId
                }),
                occurredAt = now
            },
            now,
            correlationId);
        Outbox.Add(database, outbox);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "status-changed",
                "StockDisposition",
                dispositionId,
                legalEntityId,
                null,
                new { reference, lines = linesOut.Count }),
            cancellationToken);

        if (hasAccountingScrap)
        {
            await InventoryAccounting.PostAsync(
                accounting,
                database,
                entity,
                stockPosting,
                InventoryAccounting.Scrap,
                "stock_disposition",
                dispositionId,
                InventoryAccounting.ScrapKey(dispositionId),
                "scrapValue",
                scrapValue,
                outbox,
                cancellationToken);
        }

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

        var result = await LoadAsync(database, legalEntities, tenantId, key.PostingId, cancellationToken);
        var scrapPosting = await database.StockPostings
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Kind == Kind
                    && x.SourceId == key.PostingId
                    && x.AccountingEventType == InventoryAccounting.Scrap
                    && (x.AccountingStatus == InventoryAccounting.Pending
                        || x.AccountingStatus == InventoryAccounting.Failed),
                cancellationToken);

        if (scrapPosting is not null)
        {
            var entity = await legalEntities.Get(scrapPosting.LegalEntityId, cancellationToken);
            var outbox = await InventoryAccounting.FindOutboxAsync(database, tenantId, scrapPosting.Id, cancellationToken);

            await InventoryAccounting.PostAsync(
                accounting,
                database,
                entity,
                scrapPosting,
                InventoryAccounting.Scrap,
                "stock_disposition",
                key.PostingId,
                InventoryAccounting.ScrapKey(key.PostingId),
                "scrapValue",
                scrapPosting.TotalValue,
                outbox,
                cancellationToken);
        }

        return result;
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
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No stock disposition matches the identifier.");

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
        Format.Quantity(line.Quantity, line.Uom),
        line.PriorStatus,
        line.NewStatus,
        result.Header.Reference,
        result.Header.PostedAt,
        result.Header.ActorUserId,
        result.Header.EventId,
        line.Ownership,
        line.OwnerPartyId);

    private static StockDispositionReference Reference(DispositionResult result) => new(
        result.Header.Id,
        result.Lines.FirstOrDefault()?.PostingId ?? Guid.Empty,
        result.Header.Reference);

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
        string sourceModule,
        string sourceType,
        Guid sourceId,
        string status,
        decimal quantity,
        decimal unitCost,
        decimal value,
        string currency,
        Guid actorUserId,
        Guid eventId,
        string correlationId,
        DateTimeOffset now,
        Guid? entryId = null) => new()
    {
        Id = entryId ?? Guid.NewGuid(),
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
        SourceModule = sourceModule,
        SourceType = sourceType,
        SourceId = sourceId,
        DocumentNumber = reference,
        ActorUserId = actorUserId,
        EventId = eventId,
        CorrelationId = correlationId,
        PostedAt = now,
        Ownership = line.Ownership,
        OwnerPartyId = line.OwnerPartyId
    };

    private sealed record ResolvedDispositionLine(
        Guid ItemId,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        decimal Quantity,
        string Uom,
        string TargetStatus,
        string Ownership,
        Guid? OwnerPartyId);
}
