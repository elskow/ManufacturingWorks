using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionReportsEndpoints
{
    private sealed record PreparedOutput(
        Guid ItemId,
        decimal Quantity,
        string Uom,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        decimal PlannedOutputPercentage,
        decimal YieldPercentage,
        string QualityStatus,
        string? LotCode,
        DateTimeOffset? LotExpiresAt,
        string? SerialCode);

    private static decimal? ParseActualMinutes(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            || value < 0m
            || value > 100000m
            || decimal.Round(value, 4) != value)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Actual minutes must be a non-negative decimal with at most four decimal places.",
                new Dictionary<string, string> { [field] = "0 to 100000, at most four decimal places." });
        }

        return Math.Round(value, 4, MidpointRounding.AwayFromZero);
    }

    private sealed record ConsumptionDraft(
        ProductionOrderMaterial Material,
        decimal Quantity,
        int? OperationSequence,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        string? LotCode,
        string? SerialCode,
        string? OverrideReason,
        string Field);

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

        if (order.Status is not (ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be issued material.",
                new Dictionary<string, string> { ["status"] = order.Status });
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
                        [$"lines.{index}.storageLocationId"] = "Required.",
                    });
            }

            var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"lines.{index}.quantity");
            var item = await ManufacturingItems.EnsureItemAsync(
                items,
                material.ItemId,
                cancellationToken);
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                converter,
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
                cancellationToken));
        }

        var reportId = ManufacturingRequest.DeterministicId(
            tenantId,
            $"material-issue:{order.Id}:{idempotencyKey}");

        var movement = await stockMovements.PostProductionIssue(
            new StockMovementRequest(
                $"production-issue:{order.Id}:{reportId}",
                order.LegalEntityId,
                new DocumentReference("Manufacturing", "production_order", order.Id)
                {
                    DocumentNumber = order.OrderNumber,
                    Version = order.Version,
                },
                prepared.SelectMany(x => x.MovementLines).ToList()),
            cancellationToken);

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
            CreatedAt = now,
        };

        var consumptions = new List<ProductionReportConsumption>(prepared.Count);

        foreach (var entry in prepared)
        {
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
                Quantity = entry.Quantity,
                Uom = line.Uom,
                PlannedQuantity = line.RequiredQuantity,
                OverConsumptionQuantity = entry.OverConsumption,
                OverrideReason = entry.OverrideReason,
                MovementReference = movement.DocumentNumber,
                CreatedAt = now,
            });

            database.Entry(line).CurrentValues.SetValues(line with
            {
                IssuedQuantity = Amounts.RoundQuantity(line.IssuedQuantity + entry.Quantity),
                ConsumedQuantity = Amounts.RoundQuantity(line.ConsumedQuantity + entry.Quantity),
                OverConsumedQuantity = Amounts.RoundQuantity(
                    Math.Max(line.OverConsumedQuantity, entry.OverConsumption)),
            });
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = order.Status == ProductionOrderStatuses.Released
                ? ProductionOrderStatuses.InProgress
                : order.Status,
            UpdatedAt = now,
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
            CreatedAt = now,
        });

        var reportEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                        x.OverConsumptionQuantity,
                    }),
                },
                now,
                correlationId));

        var consumedEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                        x.OverConsumptionQuantity,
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
                lines = consumptions.Count,
            }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionReportQueries.View(report, order.Uom, order.Currency, consumptions, [], []));
    }

    internal static async Task<IResult> Report(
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
        var hasProgress = body.StartedQuantity is not null
            || body.CompletedQuantity is not null
            || body.RejectedQuantity is not null
            || body.OperationSequence is not null;
        var hasOutputs = body.Outputs is { Count: > 0 };
        var hasScrap = body.Scrap is { Count: > 0 } || body.Loss is { Count: > 0 };
        var consumptionPayloads = body.Consumptions ?? Array.Empty<ProductionConsumptionPayload>();
        var hasConsumptions = consumptionPayloads.Count > 0;

        if (!hasProgress && !hasOutputs && !hasScrap && !hasConsumptions)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A production report carries progress, consumption, output, scrap, or loss.",
                new Dictionary<string, string> { ["report"] = "At least one fact." });
        }

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "production_report" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            var replayOrder = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken);

            if (replayOrder is not null)
            {
                if (hasProgress)
                {
                    await scopeAuthorizer.Demand(ManufacturingPermissions.ProgressRecord, replayOrder.LegalEntityId, cancellationToken);
                }

                if (hasOutputs || hasScrap || hasConsumptions)
                {
                    await scopeAuthorizer.Demand(ManufacturingPermissions.ConsumptionRecord, replayOrder.LegalEntityId, cancellationToken);
                }
            }

            return Results.Ok(await ProductionReportQueries.ViewAsync(
                database,
                tenantId,
                productionOrderId,
                replay.ResourceId,
                cancellationToken));
        }

        var reportedAt = (body.ReportedAt ?? now).ToUniversalTime();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        if (hasProgress)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.ProgressRecord, order.LegalEntityId, cancellationToken);
        }

        if (hasOutputs || hasScrap || hasConsumptions)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.ConsumptionRecord, order.LegalEntityId, cancellationToken);
        }

        if (order.Status is not (ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot record production.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var operations = await ProductionOrderQueries.LockOperationsAsync(database, tenantId, order.Id, cancellationToken);
        var operationBySequence = operations.ToDictionary(x => x.Sequence);
        var materials = await ProductionOrderQueries.LockMaterialsAsync(database, tenantId, order.Id, cancellationToken);

        var reportId = ManufacturingRequest.DeterministicId(
            tenantId,
            $"production-report:{order.Id}:{idempotencyKey}");

        var snapshot = ProductionDefinitionSnapshots.Parse(
            order.DefinitionSnapshot
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_SNAPSHOT_INVALID,
                "A released production order carries no definition revision."));
        var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);
        var businessDate = Format.BusinessDate(entity.TimeZone, reportedAt);

        ProductionOrderOperation? reportedOperation = null;
        decimal? laborMinutes = null;
        decimal? machineMinutes = null;
        decimal? laborRate = null;
        decimal? machineRate = null;
        decimal? overheadPercentage = null;
        decimal? startedQuantity = null;
        decimal? completedQuantity = null;
        decimal? rejectedQuantity = null;

        if (!hasProgress && (body.LaborMinutes is not null || body.MachineMinutes is not null))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Actual labor and machine minutes require operation progress facts.",
                new Dictionary<string, string> { ["laborMinutes"] = "Report progress with the actual minutes." });
        }

        if (hasProgress)
        {
            if (body.OperationSequence is not { } sequence || !operationBySequence.TryGetValue(sequence, out var operation))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The operation sequence does not belong to this production order.",
                    new Dictionary<string, string> { ["operationSequence"] = (body.OperationSequence ?? 0).ToString(CultureInfo.InvariantCulture) });
            }

            startedQuantity = body.StartedQuantity is null
                ? operation.StartedQuantity
                : ManufacturingFormat.ParseNonNegativeQuantity(body.StartedQuantity, "startedQuantity", order.Uom);
            completedQuantity = body.CompletedQuantity is null
                ? operation.CompletedQuantity
                : ManufacturingFormat.ParseNonNegativeQuantity(body.CompletedQuantity, "completedQuantity", order.Uom);
            rejectedQuantity = body.RejectedQuantity is null
                ? operation.RejectedQuantity
                : ManufacturingFormat.ParseNonNegativeQuantity(body.RejectedQuantity, "rejectedQuantity", order.Uom);

            var invalid = startedQuantity < completedQuantity + rejectedQuantity
                || startedQuantity > order.PlannedQuantity
                || startedQuantity < operation.StartedQuantity
                || completedQuantity < operation.CompletedQuantity
                || rejectedQuantity < operation.RejectedQuantity;

            if (invalid)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_OPERATION_QUANTITY_INVALID,
                    "Operation quantities must not decrease, must not exceed the planned quantity, and started must cover completed plus rejected.",
                    new Dictionary<string, string>
                    {
                        ["startedQuantity"] = startedQuantity.Value.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["completedQuantity"] = completedQuantity.Value.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["rejectedQuantity"] = rejectedQuantity.Value.ToString("0.000000", CultureInfo.InvariantCulture),
                    });
            }

            var rate = await WorkCenterQueries.RateForAsync(
                database,
                tenantId,
                operation.WorkCenterId,
                businessDate,
                cancellationToken);

            var firstReport = operation.StartedQuantity == 0
                && operation.CompletedQuantity == 0
                && operation.RejectedQuantity == 0;
            var completedDelta = Amounts.RoundQuantity(completedQuantity.Value - operation.CompletedQuantity);
            var setup = firstReport ? operation.SetupMinutes : 0;
            var minutes = Math.Round(
                setup + operation.RunTimeMinutesPerUnit * completedDelta,
                4,
                MidpointRounding.AwayFromZero);

            laborMinutes = ParseActualMinutes(body.LaborMinutes, "laborMinutes") ?? minutes;
            machineMinutes = ParseActualMinutes(body.MachineMinutes, "machineMinutes") ?? minutes;
            laborRate = rate.LaborRatePerHour;
            machineRate = rate.MachineRatePerHour;
            overheadPercentage = rate.OverheadPercentage;
            reportedOperation = operation;
        }

        var outputs = new List<PreparedOutput>();
        var outputLines = snapshot.Lines
            .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            .ToList();

        if (hasOutputs)
        {
            for (var index = 0; index < body.Outputs!.Count; index++)
            {
                var line = body.Outputs[index];

                if (line.WarehouseId == Guid.Empty || line.StorageLocationId == Guid.Empty)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A warehouse and a storage location are required on every output line.",
                        new Dictionary<string, string>
                        {
                            [$"outputs.{index}.warehouseId"] = "Required.",
                            [$"outputs.{index}.storageLocationId"] = "Required.",
                        });
                }

                var item = await ManufacturingItems.EnsureItemAsync(items, line.ItemId, cancellationToken);
                var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"outputs.{index}.quantity");
                var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                    uomConverter,
                    item,
                    quantity.Value,
                    quantity.Uom,
                    cancellationToken);

                decimal plannedPercentage;
                decimal yieldPercentage;

                if (string.Equals(order.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal))
                {
                    if (line.ItemId != order.OutputItemId)
                    {
                        throw new Rejection(
                            RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                            "A discrete order produces only its output item; co-products belong to process orders.",
                            new Dictionary<string, string> { [$"outputs.{index}.itemId"] = order.OutputItemId.ToString() });
                    }

                    if (line.PlannedOutputPercentage is not null
                        && ManufacturingFormat.ParsePercentage(
                            line.PlannedOutputPercentage,
                            $"outputs.{index}.plannedOutputPercentage",
                            0m,
                            100m) != 100m)
                    {
                        throw new Rejection(
                            RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                            "A discrete output carries 100.0000 percent; yield percentages apply to process definitions.",
                            new Dictionary<string, string> { [$"outputs.{index}.plannedOutputPercentage"] = "100.0000." });
                    }

                    plannedPercentage = 100m;
                    yieldPercentage = Amounts.RoundPercent(
                        baseQuantity / order.PlannedQuantity * 100m);
                }
                else
                {
                    var plan = outputLines.FirstOrDefault(x => x.ItemId == line.ItemId)
                        ?? throw new Rejection(
                            RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                            "The output item is not part of the pinned process definition.",
                            new Dictionary<string, string> { [$"outputs.{index}.itemId"] = line.ItemId.ToString() });

                    plannedPercentage = plan.PlannedYieldPercentage ?? 0m;

                    if (line.PlannedOutputPercentage is not null)
                    {
                        var requested = ManufacturingFormat.ParsePercentage(
                            line.PlannedOutputPercentage,
                            $"outputs.{index}.plannedOutputPercentage",
                            0.0001m,
                            100m);

                        if (requested != plannedPercentage)
                        {
                            if (!await scopeAuthorizer.Allows(ManufacturingPermissions.OrderApprove, order.LegalEntityId, cancellationToken))
                            {
                                throw new Rejection(
                                    RejectionCodes.MANUFACTURING_OVERRIDE_FORBIDDEN,
                                    "Overriding the planned output yield requires manufacturing.order.approve.",
                                    new Dictionary<string, string>
                                    {
                                        [$"outputs.{index}.plannedOutputPercentage"] = plannedPercentage.ToString("0.0000", CultureInfo.InvariantCulture),
                                    });
                            }

                            plannedPercentage = requested;
                        }
                    }

                    yieldPercentage = Amounts.RoundPercent(
                        baseQuantity / order.PlannedQuantity * 100m);
                }

                var lotId = line.LotId ?? order.OutputLotId;
                var qualityStatus = await ReceiptStatusAsync(
                    inspectionGate,
                    line.ItemId,
                    order.LegalEntityId,
                    cancellationToken);

                outputs.Add(new PreparedOutput(
                    item.ItemId,
                    baseQuantity,
                    item.BaseUom,
                    line.WarehouseId,
                    line.StorageLocationId,
                    lotId,
                    line.SerialId,
                    plannedPercentage,
                    yieldPercentage,
                    qualityStatus,
                    string.IsNullOrWhiteSpace(line.LotCode) ? null : line.LotCode.Trim(),
                    line.LotExpiresAt,
                    string.IsNullOrWhiteSpace(line.SerialCode) ? null : line.SerialCode.Trim()));
            }
        }

        if (outputs.Count > 0)
        {
            var priorOutputs = await database.ProductionReportOutputs
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
                .GroupBy(x => x.ItemId)
                .Select(group => new { ItemId = group.Key, Quantity = group.Sum(x => x.Quantity) })
                .ToListAsync(cancellationToken);
            var priorByItem = priorOutputs.ToDictionary(x => x.ItemId, x => Amounts.RoundQuantity(x.Quantity));

            foreach (var group in outputs.GroupBy(x => x.ItemId))
            {
                var plannedPercentage = group.First().PlannedOutputPercentage;
                var cap = string.Equals(order.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal)
                    || plannedPercentage <= 0m
                    ? order.PlannedQuantity
                    : Amounts.RoundQuantity(order.PlannedQuantity * plannedPercentage / 100m);
                var cumulative = Amounts.RoundQuantity(
                    priorByItem.GetValueOrDefault(group.Key) + group.Sum(x => x.Quantity));

                if (cumulative > cap)
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OPERATION_QUANTITY_INVALID,
                        "Cumulative reported output must not exceed the planned quantity for the output item.",
                        new Dictionary<string, string>
                        {
                            ["itemId"] = group.Key.ToString(),
                            ["plannedQuantity"] = cap.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["outputQuantity"] = cumulative.ToString("0.000000", CultureInfo.InvariantCulture),
                        });
                }
            }
        }

        var scrapRecords = new List<ScrapRecord>();

        async Task PrepareScrapAsync(ProductionScrapPayload payload, string kind, int index, string field)
        {
            if (!operationBySequence.ContainsKey(payload.OperationSequence))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The scrap operation sequence does not belong to this production order.",
                    new Dictionary<string, string> { [$"{field}.{index}.operationSequence"] = payload.OperationSequence.ToString(CultureInfo.InvariantCulture) });
            }

            var scrapItem = await ManufacturingItems.EnsureItemAsync(items, payload.ItemId, cancellationToken);
            var quantity = ManufacturingFormat.ParseQuantity(payload.Quantity, $"{field}.{index}.quantity");
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                uomConverter,
                scrapItem,
                quantity.Value,
                quantity.Uom,
                cancellationToken);
            var reason = Format.Text(payload.ReasonCode, $"{field}.{index}.reasonCode", 48, true);
            var note = Format.Text(payload.Note, $"{field}.{index}.note", 200, false);

            if (reason.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_SCRAP_REASON_REQUIRED,
                    "A scrap or loss record requires a reason code.",
                    new Dictionary<string, string> { [$"{field}.{index}.reasonCode"] = "Required." });
            }

            scrapRecords.Add(new ScrapRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ReportId = reportId,
                ProductionOrderId = order.Id,
                OperationSequence = payload.OperationSequence,
                ItemId = scrapItem.ItemId,
                Quantity = baseQuantity,
                Uom = scrapItem.BaseUom,
                Kind = kind,
                ReasonCode = reason,
                Note = note.Length == 0 ? null : note,
                CreatedAt = now,
            });
        }

        if (body.Scrap is { Count: > 0 })
        {
            for (var index = 0; index < body.Scrap.Count; index++)
            {
                await PrepareScrapAsync(body.Scrap[index], ScrapKinds.Scrap, index, "scrap");
            }
        }

        if (body.Loss is { Count: > 0 })
        {
            for (var index = 0; index < body.Loss.Count; index++)
            {
                await PrepareScrapAsync(body.Loss[index], ScrapKinds.Loss, index, "loss");
            }
        }

        var consumptionDrafts = new List<ConsumptionDraft>();
        var consumptionDraftByMaterial = new Dictionary<Guid, int>();

        if (consumptionPayloads.Count > 0)
        {
            for (var index = 0; index < consumptionPayloads.Count; index++)
            {
                var payload = consumptionPayloads[index];
                var field = $"consumptions.{index}";

                if (payload.OperationSequence is not { } sequence || sequence <= 0)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "Every consumption line requires an operation sequence.",
                        new Dictionary<string, string> { [$"{field}.operationSequence"] = "Required." });
                }

                if (!operationBySequence.ContainsKey(sequence))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "The consumption operation sequence does not belong to this production order.",
                        new Dictionary<string, string> { [$"{field}.operationSequence"] = sequence.ToString(CultureInfo.InvariantCulture) });
                }

                var material = ProductionStockResolution.ResolveMaterialLine(
                    materials,
                    payload.MaterialLineId,
                    payload.ItemId,
                    field);

                if (consumptionDraftByMaterial.ContainsKey(material.Id))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A material line appears twice in the consumption request.",
                        new Dictionary<string, string> { [$"{field}.materialLineId"] = "Duplicate." });
                }

                if (payload.WarehouseId == Guid.Empty || payload.StorageLocationId == Guid.Empty)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A warehouse and a storage location are required on every consumption line.",
                        new Dictionary<string, string>
                        {
                            [$"{field}.warehouseId"] = "Required.",
                            [$"{field}.storageLocationId"] = "Required.",
                        });
                }

                var quantity = ManufacturingFormat.ParseQuantity(payload.Quantity, $"{field}.quantity");
                var item = await ManufacturingItems.EnsureItemAsync(items, material.ItemId, cancellationToken);
                var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                    uomConverter,
                    item,
                    quantity.Value,
                    quantity.Uom,
                    cancellationToken);

                if (!string.Equals(item.BaseUom, material.Uom, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_UOM_CONVERSION_MISSING,
                        $"The requirement is in {material.Uom} but the item base unit is {item.BaseUom}.",
                        new Dictionary<string, string> { [$"{field}.uom"] = material.Uom });
                }

                consumptionDraftByMaterial[material.Id] = consumptionDrafts.Count;
                consumptionDrafts.Add(new ConsumptionDraft(
                    material,
                    baseQuantity,
                    sequence,
                    payload.WarehouseId,
                    payload.StorageLocationId,
                    payload.LotId,
                    payload.SerialId,
                    string.IsNullOrWhiteSpace(payload.LotCode) ? null : payload.LotCode.Trim(),
                    string.IsNullOrWhiteSpace(payload.SerialCode) ? null : payload.SerialCode.Trim(),
                    payload.OverrideReason,
                    field));
            }
        }

        if (outputs.Count > 0)
        {
            var reportedOrderOutput = Amounts.RoundQuantity(outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
            var cumulativeOutput = Amounts.RoundQuantity(order.OutputQuantity + reportedOrderOutput);
            var backflushSequence = body.OperationSequence
                ?? operations.OrderBy(x => x.Sequence).Select(x => (int?)x.Sequence).FirstOrDefault();

            foreach (var material in materials.Where(x => string.Equals(x.IssuePolicy, IssuePolicies.Backflush, StringComparison.Ordinal)))
            {
                var hasExplicit = consumptionDraftByMaterial.TryGetValue(material.Id, out var explicitIndex);
                var explicitQuantity = hasExplicit ? consumptionDrafts[explicitIndex].Quantity : 0m;
                var currentConsumed = Amounts.RoundQuantity(material.ConsumedQuantity + explicitQuantity);
                var target = order.PlannedQuantity > 0m
                    ? Amounts.RoundQuantity(material.RequiredQuantity * cumulativeOutput / order.PlannedQuantity)
                    : 0m;
                target = Math.Min(target, material.RequiredQuantity);
                var incremental = Amounts.RoundQuantity(target - currentConsumed);

                if (incremental <= 0m)
                {
                    continue;
                }

                if (hasExplicit)
                {
                    var existing = consumptionDrafts[explicitIndex];
                    consumptionDrafts[explicitIndex] = existing with
                    {
                        Quantity = Amounts.RoundQuantity(existing.Quantity + incremental),
                    };
                }
                else
                {
                    consumptionDraftByMaterial[material.Id] = consumptionDrafts.Count;
                    consumptionDrafts.Add(new ConsumptionDraft(
                        material,
                        incremental,
                        backflushSequence,
                        Guid.Empty,
                        Guid.Empty,
                        null,
                        null,
                        null,
                        null,
                        null,
                        $"materials.{material.LineNumber}"));
                }
            }
        }

        var preparedConsumptions = new List<PreparedMaterialConsumption>(consumptionDrafts.Count);
        StockMovement? consumptionMovement = null;

        if (consumptionDrafts.Count > 0)
        {
            var activeReservations = (await reservations.GetActiveByDemand(
                    order.TenantId,
                    ProductionStockResolution.OrderDemand(order),
                    cancellationToken))
                .GroupBy(x => x.ReservationId)
                .ToDictionary(x => x.Key, x => x.First());

            foreach (var draft in consumptionDrafts)
            {
                ReservationDetail? activeReservation = null;
                if (draft.Material.ReservationId is { } reservationId
                    && activeReservations.TryGetValue(reservationId, out var detail))
                {
                    activeReservation = detail;
                }

                preparedConsumptions.Add(await ProductionStockResolution.PrepareConsumptionAsync(
                    order,
                    draft.Material,
                    draft.Quantity,
                    draft.Field,
                    draft.OperationSequence,
                    draft.WarehouseId,
                    draft.StorageLocationId,
                    draft.LotId,
                    draft.SerialId,
                    draft.LotCode,
                    draft.SerialCode,
                    draft.OverrideReason,
                    activeReservation,
                    scopeAuthorizer,
                    items,
                    warehouses,
                    tracking,
                    cancellationToken));
            }

            consumptionMovement = await stockMovements.PostProductionIssue(
                new StockMovementRequest(
                    $"production-consumption:{order.Id}:{reportId}",
                    order.LegalEntityId,
                    new DocumentReference("Manufacturing", "production_order", order.Id)
                    {
                        DocumentNumber = order.OrderNumber,
                        Version = order.Version,
                    },
                    preparedConsumptions.SelectMany(x => x.MovementLines).ToList()),
                cancellationToken);
        }

        StockMovement? movement = null;

        if (outputs.Count > 0)
        {
            var priorConsumptions = await database.ProductionReportConsumptions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id && x.LotId != null)
                .Select(x => new { LotId = x.LotId!.Value, x.Quantity, x.Uom })
                .ToListAsync(cancellationToken);
            var consumedByLot = new Dictionary<Guid, (decimal Quantity, string Uom)>();

            void AddLotConsumption(Guid lotId, decimal quantity, string uom)
            {
                if (quantity <= 0m)
                {
                    return;
                }

                if (consumedByLot.TryGetValue(lotId, out var existing))
                {
                    var resolvedUom = string.Equals(existing.Uom, uom, StringComparison.OrdinalIgnoreCase) ? existing.Uom : uom;
                    consumedByLot[lotId] = (Amounts.RoundQuantity(existing.Quantity + quantity), resolvedUom);
                    return;
                }

                consumedByLot[lotId] = (Amounts.RoundQuantity(quantity), uom);
            }

            foreach (var prior in priorConsumptions)
            {
                AddLotConsumption(prior.LotId, prior.Quantity, prior.Uom);
            }

            foreach (var prepared in preparedConsumptions)
            {
                if (prepared.LotId is { } consumedLotId)
                {
                    AddLotConsumption(consumedLotId, prepared.Quantity, prepared.Material.Uom);
                }
            }

            var parentLotConsumptions = consumedByLot.Count > 0
                ? consumedByLot
                    .OrderBy(x => x.Key)
                    .Select(x => new LotConsumption(x.Key, x.Value.Quantity, x.Value.Uom))
                    .ToList()
                : null;

            var priorReports = await database.ProductionReports
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
                .ToListAsync(cancellationToken);

            var priorProductionReports = priorReports
                .Where(x => string.Equals(x.ReportType, ProductionReportTypes.Production, StringComparison.Ordinal))
                .ToList();

            var priorMaterialValue = Amounts.RoundMoney(
                priorReports
                    .Where(x => string.Equals(x.ReportType, ProductionReportTypes.MaterialIssue, StringComparison.Ordinal))
                    .Sum(x => x.MovementValue ?? 0m)
                + priorProductionReports.Sum(x => x.ConsumptionValue ?? 0m));

            var priorConversionValue = priorProductionReports
                .Sum(prior => ProductionCosts.Of(prior).Total);

            var currentConversion = ProductionCosts.Of(
                laborMinutes,
                laborRate,
                machineMinutes,
                machineRate,
                overheadPercentage);

            var accumulatedWipValue = Amounts.RoundMoney(
                priorMaterialValue
                + (consumptionMovement?.TotalValue ?? 0m)
                + priorConversionValue
                + currentConversion.Total);

            var priorOutputQuantity = await database.ProductionReportOutputs
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.ProductionOrderId == order.Id
                    && x.ItemId == order.OutputItemId
                    && x.Uom == order.Uom)
                .Select(x => (decimal?)x.Quantity)
                .SumAsync(cancellationToken) ?? 0m;

            var currentOutputQuantity = outputs
                .Where(x => x.ItemId == order.OutputItemId && string.Equals(x.Uom, order.Uom, StringComparison.Ordinal))
                .Sum(x => x.Quantity);

            var cumulativeOutputQuantity = priorOutputQuantity + currentOutputQuantity;

            decimal? wipUnitCost = cumulativeOutputQuantity > 0m
                ? Math.Round(accumulatedWipValue / cumulativeOutputQuantity, 6, MidpointRounding.AwayFromZero)
                : null;

            movement = await stockMovements.PostProductionOutput(
                new StockMovementRequest(
                    $"production-output:{order.Id}:{reportId}",
                    order.LegalEntityId,
                    new DocumentReference("Manufacturing", "production_order", order.Id)
                    {
                        DocumentNumber = order.OrderNumber,
                        Version = order.Version,
                    },
                    outputs
                        .Select(x => new StockMovementLine(
                            x.ItemId,
                            x.Quantity,
                            x.Uom,
                            x.WarehouseId,
                            x.StorageLocationId,
                            x.ItemId == order.OutputItemId && string.Equals(x.Uom, order.Uom, StringComparison.Ordinal)
                                ? wipUnitCost
                                : null,
                            x.LotId,
                            x.SerialId,
                            parentLotConsumptions,
                            x.LotCode,
                            x.LotExpiresAt,
                            x.SerialCode))
                        .ToList()),
                cancellationToken);
        }

        var report = new ProductionReport
        {
            Id = reportId,
            TenantId = tenantId,
            ProductionOrderId = order.Id,
            ReportType = ProductionReportTypes.Production,
            ReportNumber = movement?.DocumentNumber ?? consumptionMovement?.DocumentNumber,
            OperationSequence = body.OperationSequence,
            WorkCenterId = reportedOperation?.WorkCenterId,
            StartedQuantity = startedQuantity,
            CompletedQuantity = completedQuantity,
            RejectedQuantity = rejectedQuantity,
            LaborMinutes = laborMinutes,
            MachineMinutes = machineMinutes,
            LaborRatePerHour = laborRate,
            MachineRatePerHour = machineRate,
            OverheadPercentage = overheadPercentage,
            MovementValue = movement?.TotalValue,
            ConsumptionValue = consumptionMovement?.TotalValue,
            Currency = movement?.Currency ?? consumptionMovement?.Currency,
            ReportedBy = session.UserId,
            ReportedAt = reportedAt,
            CreatedAt = now,
        };

        var consumptionRecords = new List<ProductionReportConsumption>(preparedConsumptions.Count);

        foreach (var entry in preparedConsumptions)
        {
            var material = entry.Material;

            consumptionRecords.Add(new ProductionReportConsumption
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ReportId = report.Id,
                ProductionOrderId = order.Id,
                MaterialLineId = material.Id,
                OperationSequence = entry.OperationSequence,
                ItemId = material.ItemId,
                LotId = entry.LotId,
                Quantity = entry.Quantity,
                Uom = material.Uom,
                PlannedQuantity = material.RequiredQuantity,
                OverConsumptionQuantity = entry.OverConsumption,
                OverrideReason = entry.OverrideReason,
                MovementReference = consumptionMovement?.DocumentNumber ?? "",
                CreatedAt = now,
            });

            database.Entry(material).CurrentValues.SetValues(material with
            {
                IssuedQuantity = Amounts.RoundQuantity(material.IssuedQuantity + entry.Quantity),
                ConsumedQuantity = Amounts.RoundQuantity(material.ConsumedQuantity + entry.Quantity),
                OverConsumedQuantity = Amounts.RoundQuantity(
                    Math.Max(material.OverConsumedQuantity, entry.OverConsumption)),
            });
        }

        var conversionValue = Amounts.RoundMoney(ProductionCosts.Of(report).Total);

        if (conversionValue > 0m)
        {
            try
            {
                await ProductionCosts.PostWipAbsorptionAsync(
                    accounting,
                    order,
                    report,
                    session.UserId,
                    correlationId,
                    businessDate,
                    cancellationToken);
            }
            catch (Rejection rejection)
            {
                throw new Rejection(
                    rejection.Code,
                    $"The production report WIP absorption could not be posted: {rejection.Message}");
            }
        }

        var outputRecords = new List<ProductionReportOutput>(outputs.Count);

        foreach (var pair in outputs.Select((output, index) => (output, index)))
        {
            var x = pair.output;
            var lotId = x.LotId;

            if (lotId is null && x.LotCode is not null)
            {
                var resolvedLot = await tracking.ResolveLot(
                    x.ItemId,
                    x.LotCode,
                    x.LotExpiresAt,
                    true,
                    cancellationToken);
                lotId = resolvedLot.Id;
            }

            var serialId = x.SerialId;

            if (serialId is null && x.SerialCode is not null)
            {
                var resolvedSerial = await tracking.ResolveSerial(
                    x.ItemId,
                    x.SerialCode,
                    lotId,
                    true,
                    cancellationToken);

                serialId = resolvedSerial.Id;
            }

            outputRecords.Add(new ProductionReportOutput
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ReportId = reportId,
                ProductionOrderId = order.Id,
                LineNumber = pair.index + 1,
                ItemId = x.ItemId,
                LotId = lotId,
                SerialId = serialId,
                Quantity = x.Quantity,
                Uom = x.Uom,
                PlannedOutputPercentage = x.PlannedOutputPercentage,
                YieldPercentage = x.YieldPercentage,
                QualityStatus = x.QualityStatus,
                MovementReference = movement?.DocumentNumber ?? "",
                CreatedAt = now,
            });
        }

        var outputQuantity = Amounts.RoundQuantity(
            outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var scrapQuantity = Amounts.RoundQuantity(
            scrapRecords
                .Where(x => x.Kind == ScrapKinds.Scrap
                    && x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var lossQuantity = Amounts.RoundQuantity(
            scrapRecords
                .Where(x => x.Kind == ScrapKinds.Loss
                    && x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));

        var updatedOutputQuantity = Amounts.RoundQuantity(order.OutputQuantity + outputQuantity);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.InProgress,
            OutputQuantity = updatedOutputQuantity,
            ScrapQuantity = Amounts.RoundQuantity(order.ScrapQuantity + scrapQuantity),
            LossQuantity = Amounts.RoundQuantity(order.LossQuantity + lossQuantity),
            OutputLotId = order.OutputLotId
                ?? outputRecords.FirstOrDefault(x => x.ItemId == order.OutputItemId && x.LotId is not null)?.LotId,
            Yield = outputQuantity > 0
                ? Math.Round(updatedOutputQuantity / order.PlannedQuantity, 4, MidpointRounding.AwayFromZero)
                : order.Yield,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        if (reportedOperation is not null)
        {
            var status = completedQuantity!.Value + rejectedQuantity!.Value >= order.PlannedQuantity
                ? OperationStatuses.Completed
                : OperationStatuses.InProgress;

            database.Entry(reportedOperation).CurrentValues.SetValues(reportedOperation with
            {
                StartedQuantity = startedQuantity!.Value,
                CompletedQuantity = completedQuantity!.Value,
                RejectedQuantity = rejectedQuantity!.Value,
                Status = status,
            });
        }

        database.ProductionReports.Add(report);
        database.ProductionReportConsumptions.AddRange(consumptionRecords);
        database.ProductionReportOutputs.AddRange(outputRecords);
        database.ScrapRecords.AddRange(scrapRecords);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "production_report",
            Key = idempotencyKey,
            ResourceId = report.Id,
            CreatedAt = now,
        });

        var reportEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                    operationSequence = report.OperationSequence,
                    workCenterId = report.WorkCenterId,
                    startedQuantity,
                    completedQuantity,
                    rejectedQuantity,
                    appliedRates = laborRate is null
                        ? null
                        : new
                        {
                            laborRatePerHour = laborRate,
                            machineRatePerHour = machineRate,
                            overheadPercentage,
                            currency = movement?.Currency ?? consumptionMovement?.Currency ?? order.Currency,
                        },
                    consumptionValue = consumptionMovement?.TotalValue,
                    consumptions = consumptionRecords.Select(x => new
                    {
                        x.ItemId,
                        x.MaterialLineId,
                        x.OperationSequence,
                        x.LotId,
                        x.Quantity,
                        x.Uom,
                        x.OverConsumptionQuantity,
                        x.OverrideReason,
                    }),
                    outputs = outputRecords.Select(x => new
                    {
                        x.ItemId,
                        x.LotId,
                        x.SerialId,
                        x.Quantity,
                        x.Uom,
                        x.QualityStatus,
                    }),
                    scrap = scrapRecords.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.Kind,
                        x.ReasonCode,
                        x.OperationSequence,
                    }),
                },
                now,
                correlationId));

        if (consumptionMovement is not null)
        {
            var consumedEventId = Guid.NewGuid();

            Outbox.Add(
                database,
                Outbox.Create(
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
                        movementReference = consumptionMovement.DocumentNumber,
                        valuationAmount = consumptionMovement.TotalValue,
                        currency = consumptionMovement.Currency,
                        lines = consumptionRecords.Select(x => new
                        {
                            x.ItemId,
                            x.LotId,
                            x.Quantity,
                            x.Uom,
                            x.OperationSequence,
                            x.OverConsumptionQuantity,
                        }),
                    },
                    now,
                    correlationId));
        }

        if (movement is not null)
        {
            var outputEventId = Guid.NewGuid();

            Outbox.Add(
                database,
                Outbox.Create(
                    tenantId,
                    outputEventId,
                    "ProductionOutputRecorded",
                    new
                    {
                        eventId = outputEventId,
                        tenantId,
                        occurredAt = now,
                        legalEntityId = order.LegalEntityId,
                        productionOrderId = order.Id,
                        outputRecordId = report.Id,
                        stockPostingId = movement.PostingId,
                        movementReference = movement.DocumentNumber,
                        movementValue = movement.TotalValue,
                        currency = movement.Currency,
                        outputs = outputRecords.Select(x => new
                        {
                            x.ItemId,
                            x.LotId,
                            x.SerialId,
                            x.Quantity,
                            x.Uom,
                            x.QualityStatus,
                        }),
                    },
                    now,
                    correlationId));
        }

        if (scrapRecords.Count > 0)
        {
            var scrapEventId = Guid.NewGuid();

            Outbox.Add(
                database,
                Outbox.Create(
                    tenantId,
                    scrapEventId,
                    "ScrapRecorded",
                    new
                    {
                        eventId = scrapEventId,
                        tenantId,
                        occurredAt = now,
                        productionOrderId = order.Id,
                        scrapId = report.Id,
                        legalEntityId = order.LegalEntityId,
                        records = scrapRecords.Select(x => new
                        {
                            x.ItemId,
                            x.Quantity,
                            x.Uom,
                            x.Kind,
                            x.ReasonCode,
                            x.OperationSequence,
                        }),
                    },
                    now,
                    correlationId));
        }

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
                    x => x.TenantId == tenantId && x.Operation == "production_report" && x.Key == idempotencyKey,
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
            new AuditEntry("reported", "ProductionOrder", order.Id, order.LegalEntityId, null, new
            {
                reportId = report.Id,
                report.OperationSequence,
                startedQuantity,
                completedQuantity,
                rejectedQuantity,
                outputLines = outputRecords.Count,
                consumptionLines = consumptionRecords.Count,
                scrapLines = scrapRecords.Count,
                movementReference = movement?.DocumentNumber,
                consumptionReference = consumptionMovement?.DocumentNumber,
            }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionReportQueries.View(report, order.Uom, order.Currency, consumptionRecords, outputRecords, scrapRecords));
    }

    private static async Task<string> ReceiptStatusAsync(
        IInspectionGate inspectionGate,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var requirement = await inspectionGate.RequiresInspection(
            itemId,
            InspectionSourceType.ProductionOutput,
            legalEntityId,
            cancellationToken);

        return requirement.Required ? StockStatuses.QualityHold : StockStatuses.Available;
    }
}
