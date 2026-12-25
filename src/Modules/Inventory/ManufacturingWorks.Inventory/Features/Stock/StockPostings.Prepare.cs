using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.EntityFrameworkCore;
using ReservationEntity = ManufacturingWorks.Inventory.Reservation;

namespace ManufacturingWorks.Inventory;

public sealed partial class StockMovementPostings
{
    private static void ValidateRequest(StockMovementRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An idempotency key is required and may not exceed 200 characters.",
                "IdempotencyKey",
                "Required, at most 200 characters.");
        }

        if (request.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                "legalEntityId",
                "Required.");
        }

        if (request.Source is null
            || string.IsNullOrWhiteSpace(request.Source.Module)
            || string.IsNullOrWhiteSpace(request.Source.DocumentType)
            || request.Source.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A source document reference is required.",
                "source",
                "Required.");
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_POSTING_EMPTY,
                "A posting requires at least one movement line.",
                "lines",
                "At least one line is required.");
        }

        if (request.DocumentNumber is { Length: > 64 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A document number may not exceed 64 characters.",
                "documentNumber",
                "At most 64 characters.");
        }

        foreach (var line in request.Lines)
        {
            Format.EnsureIdentifier(line.ItemId, "itemId");
            Format.EnsureIdentifier(line.WarehouseId, "warehouseId");
        }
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
                    "quantity",
                    quantity.ToString(CultureInfo.InvariantCulture));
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
                        "lotCode",
                        "The item is not lot-tracked.");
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
                        "lotCode",
                        "Does not match the lot identifier.");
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
                        "serialCode",
                        "The item is not serial-tracked.");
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
                        "serialCode",
                        "Does not match the serial identifier.");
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
                        "reservationId",
                        missingReservationId.ToString());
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
                "itemId",
                itemId.ToString());
        }
        catch (Exception)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUALITY_GATE_UNAVAILABLE,
                "The inspection gate could not be reached.",
                "itemId",
                itemId.ToString());
        }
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
                    "lotId",
                    consumption.LotId.ToString());
            }

            resolved.Add(new ResolvedLotConsumption(consumption.LotId, quantity, uom));
        }

        return resolved;
    }
}
