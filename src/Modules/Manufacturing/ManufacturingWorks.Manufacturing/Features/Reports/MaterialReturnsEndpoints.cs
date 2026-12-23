using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static class MaterialReturnsEndpoints
{
    private sealed record ConsumptionSnapshot(
        Guid MaterialLineId,
        Guid? LotId,
        Guid? SerialId,
        decimal Quantity,
        decimal? UnitCost);

    private sealed record PreparedReturnLine(
        ProductionOrderMaterial Material,
        ItemSnapshot Item,
        decimal Quantity,
        string Uom,
        decimal BaseQuantity,
        decimal MaterialQuantity,
        Guid? LotId,
        Guid? SerialId,
        Guid WarehouseId,
        Guid StorageLocationId,
        string? Reason,
        decimal? UnitCost);

    internal static async Task<IResult> Create(
        Guid productionOrderId,
        CreateMaterialReturnRequest? body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IItemCatalog items,
        IWarehouseDirectory warehouses,
        IUomConverter uomConverter,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = ManufacturingIdempotency.Fingerprint(new
        {
            productionOrderId,
            body,
        });
        var existingKey = await ManufacturingIdempotency.FindAsync(
            database,
            tenantId,
            "production_material_return",
            idempotencyKey,
            cancellationToken);

        if (existingKey is not null)
        {
            ManufacturingIdempotency.EnsureMatch(existingKey, fingerprint);
            return await ReplayAsync(
                database,
                scopeAuthorizer,
                tenantId,
                productionOrderId,
                existingKey.ResourceId,
                context,
                cancellationToken);
        }

        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A material return body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var reason = Format.Text(body.Reason, "reason", 500, true);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A material return requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderManage, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);

        if (order.Status is ProductionOrderStatuses.Draft
            or ProductionOrderStatuses.Planned
            or ProductionOrderStatuses.Cancelled
            or ProductionOrderStatuses.Closed)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} does not accept material returns.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var materials = await ProductionOrderQueries.LockMaterialsAsync(database, tenantId, order.Id, cancellationToken);
        var materialById = materials.ToDictionary(x => x.Id);
        var reversedReportIds = database.ProductionReportReversals
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
            .Select(x => x.OriginalReportId);
        var consumptionRows = await database.ProductionReportConsumptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ProductionOrderId == order.Id
                && !reversedReportIds.Contains(x.ReportId))
            .Select(x => new ConsumptionSnapshot(x.MaterialLineId, x.LotId, x.SerialId, x.Quantity, x.UnitCost))
            .ToListAsync(cancellationToken);
        var allowedLots = consumptionRows
            .Where(x => x.LotId is not null)
            .GroupBy(x => x.MaterialLineId)
            .ToDictionary(
                x => x.Key,
                x => x.Select(row => row.LotId!.Value).ToHashSet());
        var allowedSerials = consumptionRows
            .Where(x => x.SerialId is not null)
            .GroupBy(x => x.MaterialLineId)
            .ToDictionary(
                x => x.Key,
                x => x.Select(row => row.SerialId!.Value).ToHashSet());
        var unitCostsByMaterial = consumptionRows
            .Where(x => x.UnitCost is not null && x.Quantity > 0m)
            .GroupBy(x => x.MaterialLineId)
            .ToDictionary(
                x => x.Key,
                x =>
                {
                    var quantity = x.Sum(row => row.Quantity);

                    return quantity > 0m
                        ? (decimal?)Math.Round(
                            x.Sum(row => row.Quantity * row.UnitCost!.Value) / quantity,
                            8,
                            MidpointRounding.AwayFromZero)
                        : null;
                });
        var seenMaterials = new HashSet<Guid>();
        var prepared = new List<PreparedReturnLine>(body.Lines.Count);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var field = $"lines.{index}";

            if (body.Lines[index] is not { } payload)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A material return line is required.",
                    new Dictionary<string, string> { [field] = "Required." });
            }

            if (payload.MaterialLineId is not { } materialLineId || materialLineId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every return line names a material line.",
                    new Dictionary<string, string> { [$"{field}.materialLineId"] = "Required." });
            }

            if (!seenMaterials.Add(materialLineId))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A material line appears twice in the return request.",
                    new Dictionary<string, string> { [$"{field}.materialLineId"] = "Duplicate." });
            }

            if (!materialById.TryGetValue(materialLineId, out var material))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The material line does not belong to this production order.",
                    new Dictionary<string, string> { [$"{field}.materialLineId"] = "Unknown material line." });
            }

            if (payload.Quantity is not { } requestedQuantity || requestedQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_QUANTITY_INVALID,
                    "A returned quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"{field}.quantity"] = "Greater than zero." });
            }

            var quantity = Amounts.RoundQuantity(requestedQuantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_QUANTITY_INVALID,
                    "A returned quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"{field}.quantity"] = "Greater than zero." });
            }

            var uom = Format.Text(payload.Uom, $"{field}.uom", 16, true);
            var lineReason = Format.Text(payload.Reason, $"{field}.reason", 500, false);
            var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, material.ItemId, cancellationToken);
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                item,
                quantity,
                uom,
                cancellationToken);

            if (baseQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_QUANTITY_INVALID,
                    "A returned quantity must convert to a positive base quantity.",
                    new Dictionary<string, string> { [$"{field}.quantity"] = "Greater than zero." });
            }

            var issuedBase = await ManufacturingItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                item,
                material.IssuedQuantity,
                material.Uom,
                cancellationToken);

            if (baseQuantity > issuedBase)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_RETURN_EXCEEDS_ISSUED,
                    $"The return exceeds the unreturned issued quantity for material line {material.LineNumber}.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity"] = $"At most {Format.QuantityValue(material.IssuedQuantity)} {material.Uom}.",
                    });
            }

            var lotId = payload.LotId is { } requestedLot && requestedLot != Guid.Empty ? requestedLot : (Guid?)null;

            if (item.Tracking.LotTracked)
            {
                if (lotId is null)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_REQUIRED,
                        $"The item {item.Code} requires a lot.",
                        new Dictionary<string, string> { [$"{field}.lotId"] = "Required for a lot-tracked item." });
                }

                if (!allowedLots.TryGetValue(material.Id, out var lots) || !lots.Contains(lotId.Value))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_MISMATCH,
                        "The lot must match a lot consumed or issued for this material line.",
                        new Dictionary<string, string> { [$"{field}.lotId"] = "Must match an issued lot." });
                }
            }
            else if (lotId is not null)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                    $"The item {item.Code} is not lot-tracked.",
                    new Dictionary<string, string> { [$"{field}.lotId"] = "The item is not lot-tracked." });
            }

            var serialId = payload.SerialId is { } requestedSerial && requestedSerial != Guid.Empty ? requestedSerial : (Guid?)null;

            if (item.Tracking.SerialTracked)
            {
                if (serialId is null)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                        $"The item {item.Code} requires a serial number.",
                        new Dictionary<string, string> { [$"{field}.serialId"] = "Required for a serial-tracked item." });
                }

                if (baseQuantity != 1m)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_QUANTITY_INVALID,
                        "A serial-tracked return line carries a quantity of exactly one.",
                        new Dictionary<string, string> { [$"{field}.quantity"] = "1.000000" });
                }

                if (!allowedSerials.TryGetValue(material.Id, out var serials) || !serials.Contains(serialId.Value))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_MISMATCH,
                        "The serial number must match a serial consumed or issued for this material line.",
                        new Dictionary<string, string> { [$"{field}.serialId"] = "Must match an issued serial." });
                }
            }
            else if (serialId is not null)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                    $"The item {item.Code} is not serial-tracked.",
                    new Dictionary<string, string> { [$"{field}.serialId"] = "The item is not serial-tracked." });
            }

            var settings = await items.GetCompanySettings(tenantId, item.ItemId, order.LegalEntityId, cancellationToken);

            if (!settings.StockManaged)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_ITEM_NOT_STOCK_MANAGED,
                    $"The item {item.Code} is not stock-managed for this legal entity.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = item.ItemId.ToString() });
            }

            var (warehouseId, storageLocationId) = await ResolveDestinationAsync(
                items,
                warehouses,
                order,
                item,
                payload,
                field,
                cancellationToken);
            var materialQuantity = string.Equals(item.BaseUom, material.Uom, StringComparison.OrdinalIgnoreCase)
                ? baseQuantity
                : Amounts.RoundQuantity(await uomConverter.Convert(
                    tenantId,
                    baseQuantity,
                    item.BaseUom,
                    material.Uom,
                    item.ItemId,
                    cancellationToken));

            prepared.Add(new PreparedReturnLine(
                material,
                item,
                quantity,
                uom,
                baseQuantity,
                materialQuantity,
                lotId,
                serialId,
                warehouseId,
                storageLocationId,
                lineReason.Length == 0 ? null : lineReason,
                unitCostsByMaterial.GetValueOrDefault(material.Id)));
        }

        var materialReturnId = ManufacturingRequest.DeterministicId(
            tenantId,
            $"material-return:{order.Id}:{idempotencyKey}");
        var returnNumber = await numbering.Allocate(
            new DocumentNumberRequest("Manufacturing", "material_return", order.LegalEntityId),
            cancellationToken);
        var movement = await stockMovements.PostProductionReturn(
            new StockMovementRequest(
                $"material-return:{materialReturnId}",
                order.LegalEntityId,
                new DocumentReference("Manufacturing", "material_return", materialReturnId)
                {
                    DocumentNumber = returnNumber.Value,
                    Version = order.Version,
                },
                prepared
                    .Select(line => new StockMovementLine(
                        line.Item.ItemId,
                        line.BaseQuantity,
                        line.Item.BaseUom,
                        line.WarehouseId,
                        line.StorageLocationId,
                        line.UnitCost,
                        line.LotId,
                        line.SerialId))
                    .ToList(),
                returnNumber.Value),
            cancellationToken);
        var materialReturn = new MaterialReturn
        {
            Id = materialReturnId,
            TenantId = tenantId,
            LegalEntityId = order.LegalEntityId,
            ProductionOrderId = order.Id,
            ReturnNumber = returnNumber.Value,
            Reason = reason,
            MovementReference = movement.DocumentNumber,
            CreatedBy = session.UserId,
            CreatedAt = now,
            Version = 1,
        };
        var materialReturnLines = prepared
            .Select(line => new MaterialReturnLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                MaterialReturnId = materialReturnId,
                ProductionOrderId = order.Id,
                MaterialLineId = line.Material.Id,
                ItemId = line.Item.ItemId,
                Quantity = line.Quantity,
                Uom = line.Uom,
                BaseQuantity = line.BaseQuantity,
                BaseUom = line.Item.BaseUom,
                LotId = line.LotId,
                SerialId = line.SerialId,
                WarehouseId = line.WarehouseId,
                StorageLocationId = line.StorageLocationId,
                Reason = line.Reason,
                CreatedAt = now,
            })
            .ToList();
        var materialUpdates = new Dictionary<Guid, ProductionOrderMaterial>();

        foreach (var line in prepared)
        {
            var current = materialUpdates.GetValueOrDefault(line.Material.Id, line.Material);
            var newIssued = Amounts.RoundQuantity(Math.Max(0m, current.IssuedQuantity - line.MaterialQuantity));

            materialUpdates[line.Material.Id] = current with
            {
                IssuedQuantity = newIssued,
                OverConsumedQuantity = Amounts.RoundQuantity(Math.Max(0m, newIssued - current.RequiredQuantity)),
            };
        }

        foreach (var update in materialUpdates.Values)
        {
            database.Entry(materialById[update.Id]).CurrentValues.SetValues(update);
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);
        database.MaterialReturns.Add(materialReturn);
        database.MaterialReturnLines.AddRange(materialReturnLines);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "production_material_return",
            Key = idempotencyKey,
            ResourceId = materialReturnId,
            RequestFingerprint = fingerprint,
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "MaterialReturned",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    legalEntityId = order.LegalEntityId,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    materialReturnId,
                    returnNumber = materialReturn.ReturnNumber,
                    reason,
                    movementReference = movement.DocumentNumber,
                    currency = movement.Currency,
                    valuationAmount = movement.TotalValue,
                    orderVersion = updatedOrder.Version,
                    lines = materialReturnLines.Select(x => new
                    {
                        x.MaterialLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.BaseQuantity,
                        x.BaseUom,
                        x.LotId,
                        x.SerialId,
                        x.WarehouseId,
                        x.StorageLocationId,
                        x.Reason,
                    }),
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var duplicateKey = await ManufacturingIdempotency.FindAsync(
                database,
                tenantId,
                "production_material_return",
                idempotencyKey,
                cancellationToken);

            if (duplicateKey is null)
            {
                throw;
            }

            ManufacturingIdempotency.EnsureMatch(duplicateKey, fingerprint);
            return await ReplayAsync(
                database,
                scopeAuthorizer,
                tenantId,
                productionOrderId,
                duplicateKey.ResourceId,
                context,
                cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                "material_returned",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { version = order.Version },
                new
                {
                    materialReturnId,
                    returnNumber = materialReturn.ReturnNumber,
                    reason,
                    movementReference = movement.DocumentNumber,
                    movementValue = movement.TotalValue,
                    orderVersion = updatedOrder.Version,
                    lines = materialReturnLines.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(updatedOrder.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}/material-returns/{materialReturnId}",
            ProductionReportQueries.MaterialReturnView(materialReturn, materialReturnLines));
    }

    internal static async Task<IResult> List(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var order = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, order.LegalEntityId, cancellationToken);

        if (legalEntityId is { } requestedEntity
            && requestedEntity != Guid.Empty
            && requestedEntity != order.LegalEntityId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the legal entity.");
        }

        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.MaterialReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var views = await ProductionReportQueries.MaterialReturnViewsAsync(database, tenantId, rows, cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<MaterialReturnView>(views, page));
    }

    private static async Task<(Guid WarehouseId, Guid StorageLocationId)> ResolveDestinationAsync(
        IItemCatalog items,
        IWarehouseDirectory warehouses,
        ProductionOrder order,
        ItemSnapshot item,
        MaterialReturnLinePayload payload,
        string field,
        CancellationToken cancellationToken)
    {
        var warehouseId = payload.WarehouseId is { } requestedWarehouse && requestedWarehouse != Guid.Empty
            ? requestedWarehouse
            : (Guid?)null;
        var locationId = payload.StorageLocationId is { } requestedLocation && requestedLocation != Guid.Empty
            ? requestedLocation
            : (Guid?)null;

        if (warehouseId is null && locationId is { } location)
        {
            var found = await warehouses.FindLocation(location, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                    "No storage location matches the identifier in this tenant.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = location.ToString() });

            if (!found.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                    "The storage location is not active.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = "Inactive." });
            }

            warehouseId = found.WarehouseId;
        }

        if (warehouseId is null)
        {
            var settings = await items.GetCompanySettings(order.TenantId, item.ItemId, order.LegalEntityId, cancellationToken);

            if (settings.DefaultWarehouseId is { } defaultWarehouse && defaultWarehouse != Guid.Empty)
            {
                warehouseId = defaultWarehouse;
                locationId ??= settings.DefaultStorageLocationId is { } defaultLocation && defaultLocation != Guid.Empty
                    ? defaultLocation
                    : null;
            }
        }

        if (warehouseId is null)
        {
            var fallback = await warehouses.FindDefault(order.LegalEntityId, order.FacilityId, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                    "The item has no default warehouse and the legal entity has no active warehouse.",
                    new Dictionary<string, string> { [$"{field}.warehouseId"] = "Required." });

            warehouseId = fallback.WarehouseId;
            locationId ??= fallback.DefaultStorageLocationId;
        }

        var storageLocationId = await ProductionStockResolution.ResolveLocationAsync(
            warehouses,
            order.LegalEntityId,
            warehouseId.Value,
            locationId,
            field,
            cancellationToken);

        return (warehouseId.Value, storageLocationId);
    }

    private static async Task<IResult> ReplayAsync(
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        Guid productionOrderId,
        Guid materialReturnId,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var order = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        var materialReturn = await database.MaterialReturns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == materialReturnId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material return matches the identifier.");
        var lines = await database.MaterialReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.MaterialReturnId == materialReturnId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        context.SetVersionHeader(order.Version);
        return Results.Ok(ProductionReportQueries.MaterialReturnView(materialReturn, lines));
    }
}
