using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Manufacturing;

internal sealed record PreparedMaterialConsumption(
    ProductionOrderMaterial Material,
    decimal Quantity,
    decimal OverConsumption,
    string? OverrideReason,
    int? OperationSequence,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    IReadOnlyList<StockMovementLine> MovementLines,
    decimal IssuedQuantity);

internal static class ProductionStockResolution
{
    internal static DocumentReference OrderDemand(ProductionOrder order) =>
        new("Manufacturing", "production_order", order.Id)
        {
            DocumentNumber = order.OrderNumber,
            Version = order.Version,
        };

    internal static ProductionOrderMaterial ResolveMaterialLine(
        IReadOnlyCollection<ProductionOrderMaterial> materials,
        Guid? materialLineId,
        Guid? itemId,
        string field)
    {
        if (materialLineId is { } lineId)
        {
            return materials.FirstOrDefault(x => x.Id == lineId)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The material line does not belong to this production order.",
                    new Dictionary<string, string> { [$"{field}.materialLineId"] = "Unknown material line." });
        }

        if (itemId is { } item)
        {
            var candidates = materials.Where(x => x.ItemId == item).ToList();
            if (candidates.Count == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No material requirement matches the item.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = "Unknown material item." });
            }

            if (candidates.Count > 1)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_MATERIAL_LINE_AMBIGUOUS,
                    "More than one material requirement uses the item.",
                    new Dictionary<string, string> { [$"{field}.materialLineId"] = "Required." });
            }

            return candidates[0];
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "Every consumption line names a material line or an item.",
            new Dictionary<string, string> { [$"{field}.materialLineId"] = "Required." });
    }

    internal static async Task<Guid> ResolveLocationAsync(
        IWarehouseDirectory warehouseDirectory,
        Guid legalEntityId,
        Guid warehouseId,
        Guid? requestedLocationId,
        string field,
        CancellationToken cancellationToken)
    {
        var locationId = requestedLocationId is { } requested && requested != Guid.Empty ? requested : (Guid?)null;
        var snapshot = await warehouseDirectory.Resolve(warehouseId, locationId, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.INVENTORY_LOCATION_INVALID,
                "No warehouse matches the identifier in this tenant.",
                new Dictionary<string, string> { [$"{field}.warehouseId"] = warehouseId.ToString() });

        if (snapshot.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_WAREHOUSE_ENTITY_MISMATCH,
                "The warehouse belongs to another legal entity.",
                new Dictionary<string, string> { [$"{field}.warehouseId"] = warehouseId.ToString() });
        }

        if (!snapshot.IsWarehouseActive)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOCATION_INVALID,
                "The warehouse is not active.",
                new Dictionary<string, string> { [$"{field}.warehouseId"] = "Inactive." });
        }

        if (locationId is { } location)
        {
            if (snapshot.RequestedLocation is not { } requestedLocation)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                    "No storage location matches the identifier in this tenant.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = location.ToString() });
            }

            if (requestedLocation.WarehouseId != warehouseId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_WAREHOUSE_MISMATCH,
                    "The storage location belongs to another warehouse.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = warehouseId.ToString() });
            }

            if (!requestedLocation.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                    "The storage location is not active.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = "Inactive." });
            }

            return location;
        }

        return snapshot.DefaultStorageLocationId
            ?? throw new Rejection(
                RejectionCodes.INVENTORY_LOCATION_INVALID,
                "The warehouse has no active default storage location.",
                new Dictionary<string, string> { [$"{field}.storageLocationId"] = "Required." });
    }

    internal static async Task<(Guid? LotId, Guid? SerialId)> ResolveTrackingAsync(
        ITrackingDirectory tracking,
        Guid itemId,
        Guid? lotId,
        string? lotCode,
        Guid? serialId,
        string? serialCode,
        CancellationToken cancellationToken)
    {
        var resolvedLotId = lotId;
        var lotText = lotCode?.Trim() ?? "";

        if (lotText.Length > 0)
        {
            var lot = await tracking.ResolveLot(itemId, lotText, null, false, cancellationToken);
            if (resolvedLotId is { } explicitLot && explicitLot != lot.Id)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_MISMATCH,
                    "The lot identifier and the lot code refer to different lots.",
                    new Dictionary<string, string> { ["lotCode"] = "Does not match the lot identifier." });
            }

            resolvedLotId = lot.Id;
        }

        var resolvedSerialId = serialId;
        var serialText = serialCode?.Trim() ?? "";

        if (serialText.Length > 0)
        {
            var serial = await tracking.ResolveSerial(itemId, serialText, resolvedLotId, false, cancellationToken);
            if (resolvedSerialId is { } explicitSerial && explicitSerial != serial.Id)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_MISMATCH,
                    "The serial identifier and the serial code refer to different serial numbers.",
                    new Dictionary<string, string> { ["serialCode"] = "Does not match the serial identifier." });
            }

            resolvedSerialId = serial.Id;
        }

        return (resolvedLotId, resolvedSerialId);
    }

    internal static async Task<PreparedMaterialConsumption> PrepareConsumptionAsync(
        ProductionOrder order,
        ProductionOrderMaterial material,
        decimal quantity,
        string field,
        int? operationSequence,
        Guid warehouseId,
        Guid storageLocationId,
        Guid? lotId,
        Guid? serialId,
        string? lotCode,
        string? serialCode,
        string? overrideReason,
        ReservationDetail? activeReservation,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IWarehouseDirectory warehouseDirectory,
        ITrackingDirectory tracking,
        bool isIssue,
        bool enforceIssuedLimit,
        decimal? movementQuantity,
        CancellationToken cancellationToken)
    {
        var reason = Format.Text(overrideReason, $"{field}.overrideReason", 200, false);
        var basisQuantity = isIssue ? material.IssuedQuantity : material.ConsumedQuantity;
        var newQuantity = Amounts.RoundQuantity(basisQuantity + quantity);
        var overConsumption = Amounts.RoundQuantity(Math.Max(0m, newQuantity - material.RequiredQuantity));
        string? storedReason = null;

        if (enforceIssuedLimit)
        {
            var remainingIssued = Amounts.RoundQuantity(material.IssuedQuantity - material.ConsumedQuantity);

            if (quantity > remainingIssued)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_CONSUMPTION_EXCEEDS_ISSUED,
                    "Consumption cannot exceed the quantity issued to the production order.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity"] = $"At most {Format.QuantityValue(Math.Max(0m, remainingIssued))} {material.Uom}.",
                    });
            }
        }

        if (overConsumption > 0m)
        {
            if (!await scopeAuthorizer.Allows(
                    ManufacturingPermissions.ConsumptionOverride,
                    order.LegalEntityId,
                    cancellationToken))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_OVERRIDE_FORBIDDEN,
                    "Consuming above the planned quantity requires manufacturing.consumption.override.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity"] = $"At most {Format.QuantityValue(material.RequiredQuantity)} {material.Uom}.",
                    });
            }

            if (reason.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_CONSUMPTION_REASON_REQUIRED,
                    "Over-consumption requires a reason.",
                    new Dictionary<string, string> { [$"{field}.overrideReason"] = "Required." });
            }

            storedReason = reason;
        }

        var stockQuantity = Amounts.RoundQuantity(Math.Max(0m, movementQuantity ?? quantity));
        Guid resolvedWarehouseId;
        Guid resolvedLocationId;
        Guid? resolvedLotId;
        Guid? resolvedSerialId;
        var movementLines = new List<StockMovementLine>(2);

        if (stockQuantity > 0m && activeReservation is not null)
        {
            resolvedWarehouseId = activeReservation.WarehouseId;
            resolvedLocationId = activeReservation.StorageLocationId;
            resolvedLotId = activeReservation.LotId;
            resolvedSerialId = activeReservation.SerialId;
            var reservedQuantity = Amounts.RoundQuantity(Math.Min(stockQuantity, activeReservation.RemainingQuantity));

            if (reservedQuantity > 0m)
            {
                movementLines.Add(new StockMovementLine(
                    material.ItemId,
                    reservedQuantity,
                    material.Uom,
                    resolvedWarehouseId,
                    resolvedLocationId,
                    LotId: resolvedLotId,
                    SerialId: resolvedSerialId,
                    ReservationId: activeReservation.ReservationId));
            }

            var extraQuantity = Amounts.RoundQuantity(stockQuantity - reservedQuantity);
            if (extraQuantity > 0m)
            {
                movementLines.Add(new StockMovementLine(
                    material.ItemId,
                    extraQuantity,
                    material.Uom,
                    resolvedWarehouseId,
                    resolvedLocationId,
                    LotId: resolvedLotId,
                    SerialId: resolvedSerialId));
            }
        }
        else
        {
            resolvedWarehouseId = warehouseId;
            resolvedLocationId = storageLocationId;

            if (stockQuantity > 0m)
            {
                if (resolvedWarehouseId == Guid.Empty || resolvedLocationId == Guid.Empty)
                {
                    var itemSettings = await items.GetCompanySettings(order.TenantId, material.ItemId, order.LegalEntityId, cancellationToken);

                    if (resolvedWarehouseId == Guid.Empty)
                    {
                        resolvedWarehouseId = itemSettings.DefaultWarehouseId is { } defaultWarehouse && defaultWarehouse != Guid.Empty
                            ? defaultWarehouse
                            : (await warehouseDirectory.FindDefault(order.LegalEntityId, order.FacilityId, cancellationToken))?.WarehouseId
                                ?? throw new Rejection(
                                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                                    "The item has no default warehouse and the legal entity has no active warehouse.",
                                    new Dictionary<string, string> { [$"{field}.warehouseId"] = "Required." });
                    }

                    if (resolvedLocationId == Guid.Empty)
                    {
                        resolvedLocationId = itemSettings.DefaultStorageLocationId ?? Guid.Empty;
                    }
                }

                resolvedLocationId = await ResolveLocationAsync(
                    warehouseDirectory,
                    order.LegalEntityId,
                    resolvedWarehouseId,
                    resolvedLocationId == Guid.Empty ? null : resolvedLocationId,
                    field,
                    cancellationToken);
            }

            var resolvedTracking = await ResolveTrackingAsync(
                tracking,
                material.ItemId,
                lotId,
                lotCode,
                serialId,
                serialCode,
                cancellationToken);
            resolvedLotId = resolvedTracking.LotId;
            resolvedSerialId = resolvedTracking.SerialId;

            if (order.ParentLotId is { } parentLotId
                && material.BomLineId is null
                && material.ItemId == order.OutputItemId)
            {
                if (resolvedLotId is null)
                {
                    resolvedLotId = parentLotId;
                }
                else if (resolvedLotId != parentLotId)
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_REWORK_LOT_INVALID,
                        "The rework order consumes its parent lot.",
                        new Dictionary<string, string> { [$"{field}.lotId"] = parentLotId.ToString() });
                }
            }

            if (stockQuantity > 0m)
            {
                movementLines.Add(new StockMovementLine(
                    material.ItemId,
                    stockQuantity,
                    material.Uom,
                    resolvedWarehouseId,
                    resolvedLocationId,
                    LotId: resolvedLotId,
                    SerialId: resolvedSerialId));
            }
        }

        return new PreparedMaterialConsumption(
            material,
            quantity,
            overConsumption,
            storedReason,
            operationSequence,
            resolvedWarehouseId,
            resolvedLocationId,
            resolvedLotId,
            resolvedSerialId,
            movementLines,
            stockQuantity);
    }
}
