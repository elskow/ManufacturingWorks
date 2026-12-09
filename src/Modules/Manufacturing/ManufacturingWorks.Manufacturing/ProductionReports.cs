using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionReportQueries
{
    internal static Task<List<ProductionReportConsumption>> ConsumptionsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid reportId,
        CancellationToken cancellationToken) =>
        database.ProductionReportConsumptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReportId == reportId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    internal static Task<List<ProductionReportOutput>> OutputsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid reportId,
        CancellationToken cancellationToken) =>
        database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReportId == reportId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static Task<List<ScrapRecord>> ScrapAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid reportId,
        CancellationToken cancellationToken) =>
        database.ScrapRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReportId == reportId)
            .OrderBy(x => x.OperationSequence)
            .ToListAsync(cancellationToken);

    internal static ProductionReportView View(
        ProductionReport report,
        string orderUom,
        IEnumerable<ProductionReportConsumption> consumptions,
        IEnumerable<ProductionReportOutput> outputs,
        IEnumerable<ScrapRecord> scrap)
    {
        var quantity = (decimal? value) => value is { } amount
            ? ManufacturingFormat.Quantity(amount, orderUom)
            : null;

        return new ProductionReportView(
            report.Id,
            report.ProductionOrderId,
            report.ReportType,
            report.ReportNumber,
            report.OperationSequence,
            report.WorkCenterId,
            quantity(report.StartedQuantity),
            quantity(report.CompletedQuantity),
            quantity(report.RejectedQuantity),
            report.LaborRatePerHour?.ToString("0.00000000", CultureInfo.InvariantCulture),
            report.MachineRatePerHour?.ToString("0.00000000", CultureInfo.InvariantCulture),
            report.OverheadPercentage?.ToString("0.0000", CultureInfo.InvariantCulture),
            report.LaborMinutes,
            report.MachineMinutes,
            report.MovementValue is { } movement
                ? ManufacturingFormat.Money(movement, report.Currency ?? "")
                : null,
            report.ReportedBy,
            report.ReportedAt,
            report.CreatedAt,
            consumptions
                .Select(x => new ProductionReportConsumptionView(
                    x.Id,
                    x.MaterialLineId,
                    x.ItemId,
                    x.LotId,
                    ManufacturingFormat.Quantity(x.Quantity, x.Uom),
                    ManufacturingFormat.Quantity(x.PlannedQuantity, x.Uom),
                    ManufacturingFormat.Quantity(x.OverConsumptionQuantity, x.Uom),
                    x.OverrideReason,
                    x.MovementReference))
                .ToList(),
            outputs
                .OrderBy(x => x.LineNumber)
                .Select(x => new ProductionReportOutputView(
                    x.Id,
                    x.LineNumber,
                    x.ItemId,
                    x.LotId,
                    x.SerialId,
                    ManufacturingFormat.Quantity(x.Quantity, x.Uom),
                    x.PlannedOutputPercentage.ToString("0.0000", CultureInfo.InvariantCulture),
                    x.YieldPercentage.ToString("0.0000", CultureInfo.InvariantCulture),
                    x.QualityStatus,
                    x.MovementReference))
                .ToList(),
            scrap
                .OrderBy(x => x.OperationSequence)
                .Select(x => new ScrapRecordView(
                    x.Id,
                    x.OperationSequence,
                    x.ItemId,
                    ManufacturingFormat.Quantity(x.Quantity, x.Uom),
                    x.Kind,
                    x.ReasonCode,
                    x.Note))
                .ToList());
    }

    internal static async Task<ProductionReportView> ViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        Guid reportId,
        CancellationToken cancellationToken)
    {
        var order = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        var report = await database.ProductionReports
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == reportId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production report matches the identifier.");

        if (report.ProductionOrderId != productionOrderId)
        {
            throw new Rejection(
                "MANUFACTURING_IDEMPOTENCY_KEY_REUSED",
                "The idempotency key belongs to another production order.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another resource." });
        }

        var consumptions = await ConsumptionsAsync(database, tenantId, reportId, cancellationToken);
        var outputs = await OutputsAsync(database, tenantId, reportId, cancellationToken);
        var scrap = await ScrapAsync(database, tenantId, reportId, cancellationToken);

        return View(report, order.Uom, consumptions, outputs, scrap);
    }
}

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
        string QualityStatus);

    internal static async Task<IResult> IssueMaterial(
        Guid productionOrderId,
        MaterialIssueRequest body,
        ManufacturingDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = ManufacturingRequest.IdempotencyKey(request);

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "production_material_issue" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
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
                "PLATFORM_SETTING_VALUE_INVALID",
                "A material issue requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var stockMovements = services.GetService<IStockMovementPostings>()
            ?? throw new Rejection(
                "MANUFACTURING_INVENTORY_UNAVAILABLE",
                "Material issues require the Inventory module to be provisioned.");

        var converter = services.GetService<IUomConverter>();
        var tolerancePercent = ManufacturingSettings.OverConsumptionTolerancePercent(
            services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>());

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        if (order.Status is not (ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress))
        {
            throw new Rejection(
                "MANUFACTURING_ORDER_STATE_INVALID",
                $"A production order in {order.Status} cannot be issued material.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var materials = await ProductionOrderQueries.LockMaterialsAsync(database, tenantId, order.Id, cancellationToken);
        var materialById = materials.ToDictionary(x => x.Id);
        var materialByItem = materials
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var prepared = new List<(ProductionOrderMaterial Line, decimal Quantity, Guid WarehouseId, Guid StorageLocationId, Guid? LotId, Guid? SerialId, decimal OverConsumption, string? OverrideReason)>();
        var seenLines = new HashSet<Guid>();

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var line = body.Lines[index];
            ProductionOrderMaterial? material;

            if (line.MaterialLineId is { } materialLineId)
            {
                if (!materialById.TryGetValue(materialLineId, out material))
                {
                    throw new Rejection(
                        "PLATFORM_RESOURCE_NOT_FOUND",
                        "The material line does not belong to this production order.",
                        new Dictionary<string, string> { [$"lines.{index}.materialLineId"] = materialLineId.ToString() });
                }
            }
            else if (line.ItemId is { } itemId)
            {
                if (!materialByItem.TryGetValue(itemId, out var candidates) || candidates.Count == 0)
                {
                    throw new Rejection(
                        "PLATFORM_RESOURCE_NOT_FOUND",
                        "The item is not a material requirement of this production order.",
                        new Dictionary<string, string> { [$"lines.{index}.itemId"] = itemId.ToString() });
                }

                if (candidates.Count > 1)
                {
                    throw new Rejection(
                        "MANUFACTURING_MATERIAL_LINE_AMBIGUOUS",
                        "The item appears on more than one requirement line; name the line explicitly.",
                        new Dictionary<string, string> { [$"lines.{index}.materialLineId"] = "Required." });
                }

                material = candidates[0];
            }
            else
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "Every issue line names a material line or an item.",
                    new Dictionary<string, string> { [$"lines.{index}.materialLineId"] = "Required." });
            }

            if (!seenLines.Add(material.Id))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A material line appears twice in the issue request.",
                    new Dictionary<string, string> { [$"lines.{index}.materialLineId"] = "Duplicate." });
            }

            if (line.WarehouseId == Guid.Empty || line.StorageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A warehouse and a storage location are required on every line.",
                    new Dictionary<string, string>
                    {
                        [$"lines.{index}.warehouseId"] = "Required.",
                        [$"lines.{index}.storageLocationId"] = "Required.",
                    });
            }

            var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"lines.{index}.quantity");
            var item = await ManufacturingItems.EnsureItemAsync(
                services.GetRequiredService<IItemCatalog>(),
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
                    "MANUFACTURING_UOM_CONVERSION_MISSING",
                    $"The requirement is in {material.Uom} but the item base unit is {item.BaseUom}.",
                    new Dictionary<string, string> { [$"lines.{index}.uom"] = material.Uom });
            }

            var newConsumed = ManufacturingFormat.RoundQuantity(material.ConsumedQuantity + baseQuantity);
            var threshold = ManufacturingFormat.RoundQuantity(
                material.RequiredQuantity + material.RequiredQuantity * tolerancePercent / 100m);
            var over = ManufacturingFormat.RoundQuantity(Math.Max(0m, newConsumed - material.RequiredQuantity));
            var overrideReason = ManufacturingFormat.Text(line.OverrideReason, $"lines.{index}.overrideReason", 200, false);

            if (newConsumed > threshold)
            {
                if (!session.Holds(ManufacturingPermissions.OrderApprove))
                {
                    throw new Rejection(
                        "MANUFACTURING_OVERRIDE_FORBIDDEN",
                        "Consuming above the planned quantity and tolerance requires manufacturing.order.approve.",
                        new Dictionary<string, string>
                        {
                            [$"lines.{index}.quantity"] = $"At most {threshold.ToString("0.000000", CultureInfo.InvariantCulture)}.",
                        });
                }

                if (overrideReason.Length == 0)
                {
                    throw new Rejection(
                        "MANUFACTURING_CONSUMPTION_REASON_REQUIRED",
                        "Over-consumption requires a reason.",
                        new Dictionary<string, string> { [$"lines.{index}.overrideReason"] = "Required." });
                }
            }

            prepared.Add((
                material,
                baseQuantity,
                line.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.SerialId,
                over,
                overrideReason.Length == 0 ? null : overrideReason));
        }

        var reportId = ManufacturingRequest.DeterministicId(
            tenantId,
            $"material-issue:{order.Id}:{idempotencyKey}");

        var movement = await stockMovements.PostGoodsIssue(
            new StockMovementRequest(
                $"production-issue:{order.Id}:{reportId}",
                order.LegalEntityId,
                new DocumentReference("Manufacturing", "production_order", order.Id)
                {
                    DocumentNumber = order.OrderNumber,
                    Version = order.Version,
                },
                prepared
                    .Select(x => new StockMovementLine(
                        x.Line.ItemId,
                        x.Quantity,
                        x.Line.Uom,
                        x.WarehouseId,
                        x.StorageLocationId,
                        null,
                        x.LotId,
                        x.SerialId))
                    .ToList()),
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
            Currency = movement.Currency,
            ReportedBy = session.UserId,
            ReportedAt = now,
            CreatedAt = now,
        };

        var consumptions = new List<ProductionReportConsumption>(prepared.Count);

        foreach (var entry in prepared)
        {
            var line = entry.Line;

            consumptions.Add(new ProductionReportConsumption
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ReportId = report.Id,
                ProductionOrderId = order.Id,
                MaterialLineId = line.Id,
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
                IssuedQuantity = ManufacturingFormat.RoundQuantity(line.IssuedQuantity + entry.Quantity),
                ConsumedQuantity = ManufacturingFormat.RoundQuantity(line.ConsumedQuantity + entry.Quantity),
                OverConsumedQuantity = ManufacturingFormat.RoundQuantity(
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
        catch (DbUpdateException exception) when (ManufacturingErrors.IsUniqueViolation(exception))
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

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry("material_issued", "ProductionOrder", order.Id, order.LegalEntityId, null, new
            {
                reportId = report.Id,
                reportNumber = report.ReportNumber,
                movementValue = movement.TotalValue,
                lines = consumptions.Count,
            }),
            cancellationToken);

        ManufacturingRequest.SetVersionHeader(context, updated.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionReportQueries.View(report, order.Uom, consumptions, [], []));
    }

    internal static async Task<IResult> Report(
        Guid productionOrderId,
        ProductionReportRequest body,
        ManufacturingDbContext database,
        IItemCatalog items,
        IServiceProvider services,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = ManufacturingRequest.IdempotencyKey(request);

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "production_report" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(await ProductionReportQueries.ViewAsync(
                database,
                tenantId,
                productionOrderId,
                replay.ResourceId,
                cancellationToken));
        }

        var hasProgress = body.StartedQuantity is not null
            || body.CompletedQuantity is not null
            || body.RejectedQuantity is not null
            || body.OperationSequence is not null;
        var hasOutputs = body.Outputs is { Count: > 0 };
        var hasScrap = body.Scrap is { Count: > 0 } || body.Loss is { Count: > 0 };

        if (!hasProgress && !hasOutputs && !hasScrap)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A production report carries progress, output, scrap, or loss.",
                new Dictionary<string, string> { ["report"] = "At least one fact." });
        }

        var reportedAt = (body.ReportedAt ?? now).ToUniversalTime();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        if (order.Status is not (ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress))
        {
            throw new Rejection(
                "MANUFACTURING_ORDER_STATE_INVALID",
                $"A production order in {order.Status} cannot record production.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var operations = await ProductionOrderQueries.LockOperationsAsync(database, tenantId, order.Id, cancellationToken);
        var operationBySequence = operations.ToDictionary(x => x.Sequence);

        var reportId = ManufacturingRequest.DeterministicId(
            tenantId,
            $"production-report:{order.Id}:{idempotencyKey}");

        var snapshot = ProductionDefinitionSnapshots.Parse(
            order.DefinitionSnapshot
            ?? throw new Rejection(
                "MANUFACTURING_DEFINITION_SNAPSHOT_INVALID",
                "A released production order carries no definition revision."));
        var entity = await services.GetRequiredService<ILegalEntityDirectory>()
            .Get(order.LegalEntityId, cancellationToken);
        var businessDate = ManufacturingFormat.BusinessDate(entity.TimeZone, reportedAt);

        ProductionOrderOperation? reportedOperation = null;
        decimal? laborMinutes = null;
        decimal? machineMinutes = null;
        decimal? laborRate = null;
        decimal? machineRate = null;
        decimal? overheadPercentage = null;
        decimal? startedQuantity = null;
        decimal? completedQuantity = null;
        decimal? rejectedQuantity = null;

        if (hasProgress)
        {
            if (body.OperationSequence is not { } sequence || !operationBySequence.TryGetValue(sequence, out var operation))
            {
                throw new Rejection(
                    "PLATFORM_RESOURCE_NOT_FOUND",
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
                    "MANUFACTURING_OPERATION_QUANTITY_INVALID",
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
            var completedDelta = ManufacturingFormat.RoundQuantity(completedQuantity.Value - operation.CompletedQuantity);
            var setup = firstReport ? operation.SetupMinutes : 0;
            var minutes = Math.Round(
                setup + operation.RunTimeMinutesPerUnit * completedDelta,
                4,
                MidpointRounding.AwayFromZero);

            laborMinutes = minutes;
            machineMinutes = minutes;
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
                        "PLATFORM_SETTING_VALUE_INVALID",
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
                    services.GetService<IUomConverter>(),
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
                            "MANUFACTURING_TYPE_MISMATCH",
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
                            "MANUFACTURING_TYPE_MISMATCH",
                            "A discrete output carries 100.0000 percent; yield percentages apply to process definitions.",
                            new Dictionary<string, string> { [$"outputs.{index}.plannedOutputPercentage"] = "100.0000." });
                    }

                    plannedPercentage = 100m;
                    yieldPercentage = ManufacturingFormat.RoundPercent(
                        baseQuantity / order.PlannedQuantity * 100m);
                }
                else
                {
                    var plan = outputLines.FirstOrDefault(x => x.ItemId == line.ItemId)
                        ?? throw new Rejection(
                            "MANUFACTURING_TYPE_MISMATCH",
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
                            if (!session.Holds(ManufacturingPermissions.OrderApprove))
                            {
                                throw new Rejection(
                                    "MANUFACTURING_OVERRIDE_FORBIDDEN",
                                    "Overriding the planned output yield requires manufacturing.order.approve.",
                                    new Dictionary<string, string>
                                    {
                                        [$"outputs.{index}.plannedOutputPercentage"] = plannedPercentage.ToString("0.0000", CultureInfo.InvariantCulture),
                                    });
                            }

                            plannedPercentage = requested;
                        }
                    }

                    yieldPercentage = ManufacturingFormat.RoundPercent(
                        baseQuantity / order.PlannedQuantity * 100m);
                }

                var lotId = line.LotId ?? order.OutputLotId;
                var qualityStatus = await ReceiptStatusAsync(
                    services,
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
                    qualityStatus));
            }
        }

        var scrapRecords = new List<ScrapRecord>();

        async Task PrepareScrapAsync(ProductionScrapPayload payload, string kind, int index, string field)
        {
            if (!operationBySequence.ContainsKey(payload.OperationSequence))
            {
                throw new Rejection(
                    "PLATFORM_RESOURCE_NOT_FOUND",
                    "The scrap operation sequence does not belong to this production order.",
                    new Dictionary<string, string> { [$"{field}.{index}.operationSequence"] = payload.OperationSequence.ToString(CultureInfo.InvariantCulture) });
            }

            var scrapItem = await ManufacturingItems.EnsureItemAsync(items, payload.ItemId, cancellationToken);
            var quantity = ManufacturingFormat.ParseQuantity(payload.Quantity, $"{field}.{index}.quantity");
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                services.GetService<IUomConverter>(),
                scrapItem,
                quantity.Value,
                quantity.Uom,
                cancellationToken);
            var reason = ManufacturingFormat.Text(payload.ReasonCode, $"{field}.{index}.reasonCode", 48, true);
            var note = ManufacturingFormat.Text(payload.Note, $"{field}.{index}.note", 200, false);

            if (reason.Length == 0)
            {
                throw new Rejection(
                    "MANUFACTURING_SCRAP_REASON_REQUIRED",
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

        StockMovement? movement = null;

        if (outputs.Count > 0)
        {
            var stockMovements = services.GetService<IStockMovementPostings>()
                ?? throw new Rejection(
                    "MANUFACTURING_INVENTORY_UNAVAILABLE",
                    "Production output requires the Inventory module to be provisioned.");

            var parentLotIds = await database.ProductionReportConsumptions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id && x.LotId != null)
                .Select(x => x.LotId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken);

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
                            null,
                            x.LotId,
                            x.SerialId,
                            parentLotIds.Count > 0 ? parentLotIds : null))
                        .ToList()),
                cancellationToken);
        }

        var report = new ProductionReport
        {
            Id = reportId,
            TenantId = tenantId,
            ProductionOrderId = order.Id,
            ReportType = ProductionReportTypes.Production,
            ReportNumber = movement?.DocumentNumber,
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
            Currency = movement?.Currency,
            ReportedBy = session.UserId,
            ReportedAt = reportedAt,
            CreatedAt = now,
        };

        var outputRecords = outputs
            .Select((x, index) => new ProductionReportOutput
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ReportId = reportId,
                ProductionOrderId = order.Id,
                LineNumber = index + 1,
                ItemId = x.ItemId,
                LotId = x.LotId,
                SerialId = x.SerialId,
                Quantity = x.Quantity,
                Uom = x.Uom,
                PlannedOutputPercentage = x.PlannedOutputPercentage,
                YieldPercentage = x.YieldPercentage,
                QualityStatus = x.QualityStatus,
                MovementReference = movement?.DocumentNumber ?? "",
                CreatedAt = now,
            })
            .ToList();

        var outputQuantity = ManufacturingFormat.RoundQuantity(
            outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var scrapQuantity = ManufacturingFormat.RoundQuantity(
            scrapRecords
                .Where(x => x.Kind == ScrapKinds.Scrap
                    && x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var lossQuantity = ManufacturingFormat.RoundQuantity(
            scrapRecords
                .Where(x => x.Kind == ScrapKinds.Loss
                    && x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));

        var updatedOutputQuantity = ManufacturingFormat.RoundQuantity(order.OutputQuantity + outputQuantity);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.InProgress,
            OutputQuantity = updatedOutputQuantity,
            ScrapQuantity = ManufacturingFormat.RoundQuantity(order.ScrapQuantity + scrapQuantity),
            LossQuantity = ManufacturingFormat.RoundQuantity(order.LossQuantity + lossQuantity),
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
                            currency = movement?.Currency ?? order.Currency,
                        },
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
        catch (DbUpdateException exception) when (ManufacturingErrors.IsUniqueViolation(exception))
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

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry("reported", "ProductionOrder", order.Id, order.LegalEntityId, null, new
            {
                reportId = report.Id,
                report.OperationSequence,
                startedQuantity,
                completedQuantity,
                rejectedQuantity,
                outputLines = outputRecords.Count,
                scrapLines = scrapRecords.Count,
                movementReference = movement?.DocumentNumber,
            }),
            cancellationToken);

        ManufacturingRequest.SetVersionHeader(context, updated.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionReportQueries.View(report, order.Uom, [], outputRecords, scrapRecords));
    }

    private static async Task<string> ReceiptStatusAsync(
        IServiceProvider services,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var gate = services.GetService<IInspectionGate>();

        if (gate is null)
        {
            return StockStatuses.Available;
        }

        var requirement = await gate.RequiresInspection(
            itemId,
            InspectionSourceType.ProductionOutput,
            legalEntityId,
            cancellationToken);

        return requirement.Required ? StockStatuses.QualityHold : StockStatuses.Available;
    }
}
