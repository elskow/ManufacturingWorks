using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionReportReversalEndpoints
{
    private sealed record ReturnPlan(
        ProductionReportConsumption Record,
        decimal MovementQuantity,
        Guid WarehouseId,
        Guid StorageLocationId);

    internal static async Task<IResult> Reverse(
        Guid productionOrderId,
        Guid reportId,
        ReverseProductionReportRequest? body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IItemCatalog items,
        IWarehouseDirectory warehouses,
        ITrackingDirectory tracking,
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
            reportId,
            reason = body?.Reason,
        });
        var existingKey = await ManufacturingIdempotency.FindAsync(
            database,
            tenantId,
            "production_report_reverse",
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

        var reason = Format.Text(body?.Reason, "reason", 500, true);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderManage, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);

        if (string.Equals(order.Status, ProductionOrderStatuses.Closed, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                "A closed production order does not accept report reversals.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var report = await database.ProductionReports
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == reportId && x.ProductionOrderId == order.Id,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production report matches the identifier.");

        var consumptions = await ProductionReportQueries.ConsumptionsAsync(database, tenantId, reportId, cancellationToken);
        var outputs = await ProductionReportQueries.OutputsAsync(database, tenantId, reportId, cancellationToken);
        var scrap = await ProductionReportQueries.ScrapAsync(database, tenantId, reportId, cancellationToken);

        if (consumptions.Any(x => x.OverConsumptionQuantity > 0m))
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.ConsumptionOverride, order.LegalEntityId, cancellationToken);
        }

        var alreadyReversed = await database.ProductionReportReversals
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.OriginalReportId == report.Id,
                cancellationToken);

        if (alreadyReversed)
        {
            throw AlreadyReversed(report.Id);
        }

        var materialIssueReport = string.Equals(report.ReportType, ProductionReportTypes.MaterialIssue, StringComparison.Ordinal);
        var returnPlans = new List<ReturnPlan>();

        for (var index = 0; index < consumptions.Count; index++)
        {
            var consumption = consumptions[index];
            var movementQuantity = consumption.MovementQuantity > 0m
                ? consumption.MovementQuantity
                : materialIssueReport ? consumption.Quantity : 0m;

            if (movementQuantity <= 0m)
            {
                continue;
            }

            if (consumption.WarehouseId is not { } warehouseId
                || warehouseId == Guid.Empty
                || consumption.StorageLocationId is not { } storageLocationId
                || storageLocationId == Guid.Empty)
            {
                throw NotAllowed(report.Id);
            }

            var field = $"consumptions.{index}";
            var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, consumption.ItemId, cancellationToken);
            var settings = await items.GetCompanySettings(tenantId, consumption.ItemId, order.LegalEntityId, cancellationToken);

            if (!settings.StockManaged)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_ITEM_NOT_STOCK_MANAGED,
                    $"The item {item.Code} is not stock-managed for this legal entity.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = item.ItemId.ToString() });
            }

            await ProductionStockResolution.ResolveLocationAsync(
                warehouses,
                order.LegalEntityId,
                warehouseId,
                storageLocationId,
                field,
                cancellationToken);
            await EnsureReturnTrackingAsync(
                tracking,
                item,
                movementQuantity,
                consumption.LotId,
                consumption.SerialId,
                field,
                now,
                cancellationToken);
            returnPlans.Add(new ReturnPlan(consumption, movementQuantity, warehouseId, storageLocationId));
        }

        var outputLines = new List<StockMovementLine>(outputs.Count);

        foreach (var output in outputs)
        {
            if (output.WarehouseId is not { } warehouseId
                || warehouseId == Guid.Empty
                || output.StorageLocationId is not { } storageLocationId
                || storageLocationId == Guid.Empty)
            {
                throw NotAllowed(report.Id);
            }

            outputLines.Add(new StockMovementLine(
                output.ItemId,
                output.Quantity,
                output.Uom,
                warehouseId,
                storageLocationId,
                output.UnitCost,
                output.LotId,
                output.SerialId));
        }

        var materials = await ProductionOrderQueries.LockMaterialsAsync(database, tenantId, order.Id, cancellationToken);
        var materialById = materials.ToDictionary(x => x.Id);
        StockMovement? outputMovement = null;

        if (outputLines.Count > 0)
        {
            outputMovement = await stockMovements.PostGoodsIssue(
                new StockMovementRequest(
                    $"production-report-reverse:{report.Id}",
                    order.LegalEntityId,
                    new DocumentReference("Manufacturing", "production_report", report.Id)
                    {
                        DocumentNumber = report.ReportNumber,
                        Version = order.Version,
                    },
                    outputLines),
                cancellationToken);
        }

        StockMovement? returnMovement = null;

        if (returnPlans.Count > 0)
        {
            returnMovement = await stockMovements.PostProductionReturn(
                new StockMovementRequest(
                    $"production-report-reverse:{report.Id}",
                    order.LegalEntityId,
                    new DocumentReference("Manufacturing", "production_report", report.Id)
                    {
                        DocumentNumber = report.ReportNumber,
                        Version = order.Version,
                    },
                    returnPlans
                        .Select(plan => new StockMovementLine(
                            plan.Record.ItemId,
                            plan.MovementQuantity,
                            plan.Record.Uom,
                            plan.WarehouseId,
                            plan.StorageLocationId,
                            plan.Record.UnitCost,
                            plan.Record.LotId,
                            plan.Record.SerialId))
                        .ToList()),
                cancellationToken);
        }

        var movementReferences = new List<string>();

        if (outputMovement is not null)
        {
            movementReferences.Add(outputMovement.DocumentNumber);
        }

        if (returnMovement is not null)
        {
            movementReferences.Add(returnMovement.DocumentNumber);
        }

        var movementReference = Format.TrimTo(string.Join(", ", movementReferences), 256);
        var materialUpdates = new Dictionary<Guid, ProductionOrderMaterial>();

        foreach (var consumption in consumptions)
        {
            if (!materialById.TryGetValue(consumption.MaterialLineId, out var material))
            {
                throw NotAllowed(report.Id);
            }

            var movementQuantity = consumption.MovementQuantity > 0m
                ? consumption.MovementQuantity
                : materialIssueReport ? consumption.Quantity : 0m;
            var current = materialUpdates.GetValueOrDefault(material.Id, material);
            var newIssued = movementQuantity > 0m
                ? Amounts.RoundQuantity(Math.Max(0m, current.IssuedQuantity - movementQuantity))
                : current.IssuedQuantity;
            var newConsumed = materialIssueReport
                ? current.ConsumedQuantity
                : Amounts.RoundQuantity(Math.Max(0m, current.ConsumedQuantity - consumption.Quantity));
            var newOverConsumed = Amounts.RoundQuantity(
                Math.Max(0m, (materialIssueReport ? newIssued : newConsumed) - material.RequiredQuantity));

            materialUpdates[material.Id] = current with
            {
                IssuedQuantity = newIssued,
                ConsumedQuantity = newConsumed,
                OverConsumedQuantity = newOverConsumed,
            };
        }

        foreach (var update in materialUpdates.Values)
        {
            database.Entry(materialById[update.Id]).CurrentValues.SetValues(update);
        }

        var reversedOutputQuantity = Amounts.RoundQuantity(outputs
            .Where(x => x.ItemId == order.OutputItemId && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Quantity));
        var reversedScrapQuantity = Amounts.RoundQuantity(scrap
            .Where(x => x.Kind == ScrapKinds.Scrap
                && x.ItemId == order.OutputItemId
                && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Quantity));
        var reversedLossQuantity = Amounts.RoundQuantity(scrap
            .Where(x => x.Kind == ScrapKinds.Loss
                && x.ItemId == order.OutputItemId
                && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Quantity));
        var updatedOutputQuantity = Amounts.RoundQuantity(Math.Max(0m, order.OutputQuantity - reversedOutputQuantity));
        var updatedScrapQuantity = Amounts.RoundQuantity(Math.Max(0m, order.ScrapQuantity - reversedScrapQuantity));
        var updatedLossQuantity = Amounts.RoundQuantity(Math.Max(0m, order.LossQuantity - reversedLossQuantity));
        var updatedYield = updatedOutputQuantity > 0m
            ? Math.Round(updatedOutputQuantity / order.PlannedQuantity, 4, MidpointRounding.AwayFromZero)
            : (decimal?)null;
        var reopen = outputs.Count > 0
            && string.Equals(order.Status, ProductionOrderStatuses.Completed, StringComparison.Ordinal);
        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = reopen ? ProductionOrderStatuses.Released : order.Status,
            OutputQuantity = updatedOutputQuantity,
            ScrapQuantity = updatedScrapQuantity,
            LossQuantity = updatedLossQuantity,
            Yield = updatedYield,
            CompletedAt = reopen ? null : order.CompletedAt,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var reversal = new ProductionReportReversal
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OriginalReportId = report.Id,
            ProductionOrderId = order.Id,
            Reason = reason,
            ReversalMovementReference = movementReference,
            CreatedBy = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        database.ProductionReportReversals.Add(reversal);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "production_report_reverse",
            Key = idempotencyKey,
            ResourceId = reversal.Id,
            RequestFingerprint = fingerprint,
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionReportReversed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    legalEntityId = order.LegalEntityId,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    reportId = report.Id,
                    reportNumber = report.ReportNumber,
                    reportType = report.ReportType,
                    reversalId = reversal.Id,
                    reason,
                    movementReference,
                    outputMovementReference = outputMovement?.DocumentNumber,
                    consumptionMovementReference = returnMovement?.DocumentNumber,
                    orderStatus = updatedOrder.Status,
                    orderVersion = updatedOrder.Version,
                    reopened = reopen,
                    outputs = outputs.Select(x => new
                    {
                        x.ItemId,
                        x.LotId,
                        x.SerialId,
                        x.Quantity,
                        x.Uom,
                    }),
                    consumptions = consumptions.Select(x => new
                    {
                        x.MaterialLineId,
                        x.ItemId,
                        x.LotId,
                        x.SerialId,
                        x.Quantity,
                        x.Uom,
                        movementQuantity = x.MovementQuantity > 0m
                            ? x.MovementQuantity
                            : materialIssueReport ? x.Quantity : 0m,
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
                "production_report_reverse",
                idempotencyKey,
                cancellationToken);

            if (duplicateKey is not null)
            {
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

            var duplicateReversal = await database.ProductionReportReversals
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId && x.OriginalReportId == report.Id,
                    cancellationToken);

            if (duplicateReversal)
            {
                throw AlreadyReversed(report.Id);
            }

            throw;
        }

        await auditTrail.Append(
            new AuditEntry(
                "production_report_reversed",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new
                {
                    status = order.Status,
                    version = order.Version,
                    outputQuantity = order.OutputQuantity,
                },
                new
                {
                    reversalId = reversal.Id,
                    reportId = report.Id,
                    reportNumber = report.ReportNumber,
                    reason,
                    movementReference,
                    orderStatus = updatedOrder.Status,
                    orderVersion = updatedOrder.Version,
                    reopened = reopen,
                }),
            cancellationToken);

        context.SetVersionHeader(updatedOrder.Version);
        return Results.Ok(ProductionReportQueries.ReversalView(reversal));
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
        var query = database.ProductionReportReversals
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ProductionReportReversalView>(
            rows.Select(ProductionReportQueries.ReversalView).ToList(),
            page));
    }

    private static async Task<IResult> ReplayAsync(
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        Guid productionOrderId,
        Guid reversalId,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var order = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        var reversal = await database.ProductionReportReversals
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == reversalId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No report reversal matches the identifier.");

        context.SetVersionHeader(order.Version);
        return Results.Ok(ProductionReportQueries.ReversalView(reversal));
    }

    private static async Task EnsureReturnTrackingAsync(
        ITrackingDirectory tracking,
        ItemSnapshot item,
        decimal quantity,
        Guid? lotId,
        Guid? serialId,
        string field,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (item.Tracking.LotTracked && lotId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_REQUIRED,
                $"The item {item.Code} requires a lot.",
                new Dictionary<string, string> { [$"{field}.lotId"] = "Required for a lot-tracked item." });
        }

        if (lotId is { } resolvedLotId)
        {
            var lot = await tracking.FindLot(resolvedLotId, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_FOUND,
                    "No lot matches the identifier.",
                    new Dictionary<string, string> { [$"{field}.lotId"] = resolvedLotId.ToString() });
            if (lot.ItemId != item.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_ITEM_MISMATCH,
                    "The lot belongs to another item.",
                    new Dictionary<string, string> { [$"{field}.lotId"] = lot.Id.ToString() });
            }

            if (item.Tracking.ExpiryRequired && (lot.ExpiresAt is null || lot.ExpiresAt < now))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_EXPIRED,
                    "The lot carries no valid expiry for an expiry-controlled item.",
                    new Dictionary<string, string> { [$"{field}.lotId"] = lot.Id.ToString() });
            }
        }

        if (item.Tracking.SerialTracked)
        {
            if (serialId is null)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                    $"The item {item.Code} requires a serial number.",
                    new Dictionary<string, string> { [$"{field}.serialId"] = "Required for a serial-tracked item." });
            }

            if (quantity != 1m)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_QUANTITY_INVALID,
                    "A serial-tracked line carries a quantity of exactly one.",
                    new Dictionary<string, string> { [$"{field}.quantity"] = Amounts.RoundQuantity(quantity).ToString(System.Globalization.CultureInfo.InvariantCulture) });
            }

            var serial = await tracking.FindSerial(serialId.Value, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_NOT_FOUND,
                    "No serial number matches the identifier.",
                    new Dictionary<string, string> { [$"{field}.serialId"] = serialId.Value.ToString() });
            if (serial.ItemId != item.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_ITEM_MISMATCH,
                    "The serial number belongs to another item.",
                    new Dictionary<string, string> { [$"{field}.serialId"] = serial.Id.ToString() });
            }

            if (lotId is { } linkedLotId && serial.LotId is { } serialLotId && serialLotId != linkedLotId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_LOT_MISMATCH,
                    "The serial number belongs to another lot.",
                    new Dictionary<string, string> { [$"{field}.serialId"] = serial.Id.ToString() });
            }
        }
    }

    private static Rejection AlreadyReversed(Guid reportId) =>
        new(
            RejectionCodes.MANUFACTURING_REPORT_ALREADY_REVERSED,
            "The production report has already been reversed.",
            new Dictionary<string, string> { ["originalReportId"] = reportId.ToString() });

    private static Rejection NotAllowed(Guid reportId) =>
        new(
            RejectionCodes.MANUFACTURING_REPORT_REVERSAL_NOT_ALLOWED,
            "The production report lacks the recorded warehouse, location, or movement details required for reversal.",
            new Dictionary<string, string> { ["originalReportId"] = reportId.ToString() });
}
