using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;
using ReservationEntity = ManufacturingWorks.Inventory.Reservation;

namespace ManufacturingWorks.Inventory;

public sealed partial class StockMovementPostings
{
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
                            "reservationId",
                            reservationId.ToString());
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
                    var consumedReservation = reservation;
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

                    InventoryOutbox.Publish(
                        database,
                        context.TenantId,
                        "ReservationConsumed",
                        consumedEventId => new
                        {
                            eventId = consumedEventId,
                            tenantId = context.TenantId,
                            legalEntityId = consumedReservation.LegalEntityId,
                            reservationId = consumedReservation.Id,
                            consumedReservation.ItemId,
                            consumedReservation.WarehouseId,
                            consumedReservation.StorageLocationId,
                            consumedReservation.LotId,
                            consumedReservation.SerialId,
                            ownership = consumedReservation.Ownership,
                            ownerPartyId = consumedReservation.OwnerPartyId,
                            quantity = reservationQuantity,
                            consumedQuantity,
                            remainingOpenQuantity = remainingOpen,
                            uom = consumedReservation.Uom,
                            postingId,
                            demand = new
                            {
                                module = consumedReservation.DemandModule,
                                documentType = consumedReservation.DemandType,
                                documentId = consumedReservation.DemandId
                            },
                            occurredAt = now
                        },
                        now,
                        context.CorrelationId);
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

    private static StockKey Key(PostingLine line) => new(
        line.ItemId,
        line.WarehouseId,
        line.StorageLocationId,
        line.LotId,
        line.SerialId,
        line.StockStatus,
        line.Ownership,
        line.OwnerPartyId);

    private static Guid? ProductionOrderId(DocumentReference source) =>
        string.Equals(source.Module, "Manufacturing", StringComparison.OrdinalIgnoreCase)
            && string.Equals(source.DocumentType, "production_order", StringComparison.OrdinalIgnoreCase)
                ? source.DocumentId
                : null;
}
