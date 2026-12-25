using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionReportsEndpoints
{
    internal static async Task<IResult> IssueMaterial(
        Guid productionOrderId,
        MaterialIssueRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IStockReservations reservations,
        IItemCatalog items,
        IWarehouseDirectory warehouses,
        ITrackingDirectory tracking,
        IStockAvailabilityReader availability,
        IManufacturingQualityGate qualityGate,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = request.IdempotencyKey();

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "production_material_issue" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            var replayOrder = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken);

            if (replayOrder is not null)
            {
                await scopeAuthorizer.Demand(ManufacturingPermissions.MaterialRequest, replayOrder.LegalEntityId, cancellationToken);
            }

            return Results.Ok(await ProductionReportQueries.ViewAsync(
                database,
                tenantId,
                productionOrderId,
                replay.ResourceId,
                cancellationToken));
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A material issue requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var converter = uomConverter;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.MaterialRequest, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);

        if (order.Status is not (ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be issued material.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        if (string.Equals(order.Status, ProductionOrderStatuses.Released, StringComparison.Ordinal))
        {
            await ProductionOrderValidation.EnsureStartAllowedAsync(
                database,
                availability,
                qualityGate,
                order,
                cancellationToken);
        }

        var materials = await ProductionOrderQueries.LockMaterialsAsync(database, tenantId, order.Id, cancellationToken);
        var requests = new List<(ProductionOrderMaterial Material, decimal Quantity, int Index, Guid WarehouseId, Guid StorageLocationId, Guid? LotId, Guid? SerialId, string? LotCode, string? SerialCode, string? OverrideReason)>();
        var seenLines = new HashSet<Guid>();

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var line = body.Lines[index];
            var material = ProductionStockResolution.ResolveMaterialLine(
                materials,
                line.MaterialLineId,
                line.ItemId,
                $"lines.{index}");

            if (!seenLines.Add(material.Id))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A material line appears twice in the issue request.",
                    new Dictionary<string, string> { [$"lines.{index}.materialLineId"] = "Duplicate." });
            }

            if (line.WarehouseId == Guid.Empty || line.StorageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A warehouse and a storage location are required on every line.",
                    new Dictionary<string, string>
                    {
                        [$"lines.{index}.warehouseId"] = "Required.",
                        [$"lines.{index}.storageLocationId"] = "Required."
                    });
            }

            var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"lines.{index}.quantity");
            var item = await ManufacturingItems.EnsureItemAsync(
                items,
                tenantId,
                material.ItemId,
                cancellationToken);
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                converter,
                tenantId,
                item,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            if (!string.Equals(item.BaseUom, material.Uom, StringComparison.OrdinalIgnoreCase))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_UOM_CONVERSION_MISSING,
                    $"The requirement is in {material.Uom} but the item base unit is {item.BaseUom}.",
                    new Dictionary<string, string> { [$"lines.{index}.uom"] = material.Uom });
            }

            requests.Add((
                material,
                baseQuantity,
                index,
                line.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.SerialId,
                string.IsNullOrWhiteSpace(line.LotCode) ? null : line.LotCode.Trim(),
                string.IsNullOrWhiteSpace(line.SerialCode) ? null : line.SerialCode.Trim(),
                line.OverrideReason));
        }

        var activeReservations = (await reservations.GetActiveByDemand(
                order.TenantId,
                ProductionStockResolution.OrderDemand(order),
                cancellationToken))
            .GroupBy(x => x.ReservationId)
            .ToDictionary(x => x.Key, x => x.First());
        var prepared = new List<PreparedMaterialConsumption>(requests.Count);

        foreach (var entry in requests)
        {
            ReservationDetail? activeReservation = null;
            if (entry.Material.ReservationId is { } reservationId
                && activeReservations.TryGetValue(reservationId, out var detail))
            {
                activeReservation = detail;
            }

            prepared.Add(await ProductionStockResolution.PrepareConsumptionAsync(
                order,
                entry.Material,
                entry.Quantity,
                $"lines.{entry.Index}",
                null,
                entry.WarehouseId,
                entry.StorageLocationId,
                entry.LotId,
                entry.SerialId,
                entry.LotCode,
                entry.SerialCode,
                entry.OverrideReason,
                activeReservation,
                scopeAuthorizer,
                items,
                warehouses,
                tracking,
                isIssue: true,
                enforceIssuedLimit: false,
                movementQuantity: null,
                cancellationToken));
        }

        var reportId = ManufacturingRequest.DeterministicId(
            tenantId,
            $"material-issue:{order.Id}:{idempotencyKey}");

        var movementLineCounts = prepared.Select(x => x.MovementLines.Count).ToList();
        var movement = await stockMovements.PostProductionIssue(
            new StockMovementRequest(
                $"production-issue:{order.Id}:{reportId}",
                order.LegalEntityId,
                new DocumentReference("Manufacturing", "production_order", order.Id)
                {
                    DocumentNumber = order.OrderNumber,
                    Version = order.Version
                },
                prepared.SelectMany(x => x.MovementLines).ToList()),
            cancellationToken);
        var consumptionUnitCosts = new List<decimal?>(prepared.Count);
        var movementLineIndex = 0;

        foreach (var lineCount in movementLineCounts)
        {
            consumptionUnitCosts.Add(AverageUnitCost(movement, movementLineIndex, lineCount));
            movementLineIndex += lineCount;
        }

        var report = new ProductionReport
        {
            Id = reportId,
            TenantId = tenantId,
            ProductionOrderId = order.Id,
            ReportType = ProductionReportTypes.MaterialIssue,
            ReportNumber = movement.DocumentNumber,
            OperationSequence = null,
            WorkCenterId = null,
            StartedQuantity = null,
            CompletedQuantity = null,
            RejectedQuantity = null,
            LaborMinutes = null,
            MachineMinutes = null,
            LaborRatePerHour = null,
            MachineRatePerHour = null,
            OverheadPercentage = null,
            MovementValue = movement.TotalValue,
            ConsumptionValue = null,
            Currency = movement.Currency,
            ReportedBy = session.UserId,
            ReportedAt = now,
            CreatedAt = now
        };

        var consumptions = new List<ProductionReportConsumption>(prepared.Count);

        for (var preparedIndex = 0; preparedIndex < prepared.Count; preparedIndex++)
        {
            var entry = prepared[preparedIndex];
            var line = entry.Material;

            consumptions.Add(new ProductionReportConsumption
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ReportId = report.Id,
                ProductionOrderId = order.Id,
                MaterialLineId = line.Id,
                OperationSequence = null,
                ItemId = line.ItemId,
                LotId = entry.LotId,
                SerialId = entry.SerialId,
                WarehouseId = entry.WarehouseId == Guid.Empty ? null : entry.WarehouseId,
                StorageLocationId = entry.StorageLocationId == Guid.Empty ? null : entry.StorageLocationId,
                Quantity = entry.Quantity,
                Uom = line.Uom,
                MovementQuantity = entry.IssuedQuantity,
                UnitCost = consumptionUnitCosts[preparedIndex],
                PlannedQuantity = line.RequiredQuantity,
                OverConsumptionQuantity = entry.OverConsumption,
                OverrideReason = entry.OverrideReason,
                MovementReference = movement.DocumentNumber,
                CreatedAt = now
            });

            database.Entry(line).CurrentValues.SetValues(line with
            {
                IssuedQuantity = Amounts.RoundQuantity(line.IssuedQuantity + entry.IssuedQuantity),
                OverConsumedQuantity = Amounts.RoundQuantity(
                    Math.Max(line.OverConsumedQuantity, entry.OverConsumption))
            });
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = order.Status == ProductionOrderStatuses.Released
                ? ProductionOrderStatuses.InProgress
                : order.Status,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);
        database.ProductionReports.Add(report);
        database.ProductionReportConsumptions.AddRange(consumptions);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "production_material_issue",
            Key = idempotencyKey,
            ResourceId = report.Id,
            CreatedAt = now
        });

        var reportEventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                reportEventId,
                "ProductionReportRecorded",
                new
                {
                    eventId = reportEventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    reportId = report.Id,
                    reportType = report.ReportType,
                    reportNumber = report.ReportNumber,
                    movementValue = movement.TotalValue,
                    currency = movement.Currency,
                    lines = consumptions.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.LotId,
                        x.OverConsumptionQuantity
                    })
                },
                now,
                correlationId));

        var consumedEventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                consumedEventId,
                "MaterialConsumed",
                new
                {
                    eventId = consumedEventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    consumptionId = report.Id,
                    legalEntityId = order.LegalEntityId,
                    movementReference = movement.DocumentNumber,
                    valuationAmount = movement.TotalValue,
                    currency = movement.Currency,
                    lines = consumptions.Select(x => new
                    {
                        x.ItemId,
                        x.LotId,
                        x.Quantity,
                        x.Uom,
                        x.OverConsumptionQuantity
                    })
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

            var existing = await database.IdempotencyKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Operation == "production_material_issue" && x.Key == idempotencyKey,
                    cancellationToken);

            if (existing is null)
            {
                throw;
            }

            return Results.Ok(await ProductionReportQueries.ViewAsync(
                database,
                tenantId,
                order.Id,
                existing.ResourceId,
                cancellationToken));
        }

        await auditTrail.Append(
            new AuditEntry("material_issued", "ProductionOrder", order.Id, order.LegalEntityId, null, new
            {
                reportId = report.Id,
                reportNumber = report.ReportNumber,
                movementValue = movement.TotalValue,
                lines = consumptions.Count
            }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionReportQueries.View(report, order.Uom, order.Currency, consumptions, [], []));
    }

    private static decimal? AverageUnitCost(StockMovement movement, int startLineIndex, int lineCount)
    {
        decimal quantity = 0m;
        decimal value = 0m;

        for (var index = startLineIndex; index < startLineIndex + lineCount; index++)
        {
            var result = movement.Lines.FirstOrDefault(x => x.LineIndex == index);

            if (result is { UnitCost: { } unitCost } && result.AcceptedQuantity > 0m)
            {
                quantity += result.AcceptedQuantity;
                value += result.AcceptedQuantity * unitCost;
            }
        }

        return quantity > 0m
            ? Math.Round(value / quantity, 8, MidpointRounding.AwayFromZero)
            : null;
    }

    internal static async Task<IResult> ListReports(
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
        var query = database.ProductionReports
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var views = await ProductionReportQueries.ViewsAsync(database, tenantId, order, rows, cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ProductionReportView>(views, page));
    }

    internal static async Task<IResult> ListScrap(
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
        var query = database.ScrapRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var views = await ProductionReportQueries.ScrapHistoryAsync(database, tenantId, rows, cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ScrapHistoryView>(views, page));
    }

    internal static Task<IResult> Report(
        Guid productionOrderId,
        ProductionReportRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IStockMovementPostings stockMovements,
        IStockReservations reservations,
        IWarehouseDirectory warehouses,
        ITrackingDirectory tracking,
        IAccountingPosting accounting,
        ILegalEntityDirectory legalEntities,
        IInspectionGate inspectionGate,
        IManufacturingQualityGate qualityGate,
        IStockAvailabilityReader availability,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = request.IdempotencyKey();

        return ProductionReportRecorder.RecordAsync(
            new ProductionReportRecorder.ProductionReportCommand(
                productionOrderId,
                body,
                tenantId,
                session.UserId,
                now,
                correlationId,
                idempotencyKey),
            database,
            scopeAuthorizer,
            items,
            stockMovements,
            reservations,
            warehouses,
            tracking,
            accounting,
            legalEntities,
            inspectionGate,
            qualityGate,
            availability,
            auditTrail,
            uomConverter,
            context,
            cancellationToken);
    }
}
