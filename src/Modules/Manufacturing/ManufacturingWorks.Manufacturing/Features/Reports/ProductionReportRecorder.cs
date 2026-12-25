using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionReportRecorder
{
    internal sealed record ProductionReportCommand(
        Guid ProductionOrderId,
        ProductionReportRequest Body,
        Guid TenantId,
        Guid UserId,
        DateTimeOffset Now,
        string CorrelationId,
        string IdempotencyKey);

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

    private sealed record RecorderDependencies(
        ManufacturingDbContext Database,
        IScopeAuthorizer ScopeAuthorizer,
        IItemCatalog Items,
        IStockMovementPostings StockMovements,
        IStockReservations Reservations,
        IWarehouseDirectory Warehouses,
        ITrackingDirectory Tracking,
        IAccountingPosting Accounting,
        ILegalEntityDirectory LegalEntities,
        IInspectionGate InspectionGate,
        IManufacturingQualityGate QualityGate,
        IStockAvailabilityReader Availability,
        IAuditTrail AuditTrail,
        IUomConverter UomConverter,
        HttpContext HttpContext);

    private abstract record InputResolution;

    private sealed record ReplayedInput(ProductionReportView View) : InputResolution;

    private sealed record AcceptedInput(ReportInput Input) : InputResolution;

    private sealed record ReportInput(
        ProductionReportRequest Body,
        bool HasProgress,
        bool HasOutputs,
        bool HasScrap,
        bool HasConsumptions,
        IReadOnlyList<ProductionConsumptionPayload> ConsumptionPayloads,
        DateTimeOffset ReportedAt);

    private sealed record ReportContext(
        ProductionOrder Order,
        IReadOnlyList<ProductionOrderOperation> Operations,
        IReadOnlyDictionary<int, ProductionOrderOperation> OperationBySequence,
        IReadOnlyList<ProductionOrderMaterial> Materials,
        Guid ReportId,
        ProductionDefinitionSnapshot Snapshot,
        DateOnly BusinessDate,
        string TimeZone,
        ProductionOrderOperation? ReportedOperation,
        decimal? LaborMinutes,
        decimal? MachineMinutes,
        decimal? LaborRate,
        decimal? MachineRate,
        decimal? OverheadPercentage,
        decimal? StartedQuantity,
        decimal? CompletedQuantity,
        decimal? RejectedQuantity,
        string? ReportedAtReason,
        string? ProgressOverrideReason,
        bool SequenceOverrideUsed,
        bool ProgressOverrideUsed);

    private sealed record OutputScrapPlan(
        IReadOnlyList<PreparedOutput> Outputs,
        IReadOnlyList<ScrapRecord> ScrapRecords);

    private sealed record ConsumptionStockPlan(
        IReadOnlyList<PreparedMaterialConsumption> PreparedConsumptions,
        StockMovement? ConsumptionMovement,
        StockMovement? Movement,
        IReadOnlyDictionary<Guid, decimal?> ConsumptionUnitCosts,
        IReadOnlyDictionary<Guid, decimal?> OutputUnitCosts);

    private sealed record PersistedReport(
        ProductionReport Report,
        IReadOnlyList<ProductionReportConsumption> ConsumptionRecords,
        IReadOnlyList<ProductionReportOutput> OutputRecords,
        ProductionOrder UpdatedOrder);

    internal static async Task<IResult> RecordAsync(
        ProductionReportCommand command,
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
        IUomConverter uomConverter,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var dependencies = new RecorderDependencies(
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
            httpContext);

        var resolution = await ResolveInputAsync(command, dependencies, cancellationToken);

        if (resolution is ReplayedInput replayed)
        {
            return Results.Ok(replayed.View);
        }

        var input = ((AcceptedInput)resolution).Input;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var reportContext = await ResolveReportContextAsync(command, input, dependencies, cancellationToken);
        var plan = await PlanOutputsAndScrapAsync(command, input, reportContext, dependencies, cancellationToken);
        var stock = await ConsumeMaterialsAndPostStockAsync(command, input, reportContext, plan, dependencies, cancellationToken);
        var persisted = await PersistReportAndAccountingAsync(command, input, reportContext, plan, stock, dependencies, cancellationToken);

        return await FinalizeOutboxAuditAndResponseAsync(
            command,
            reportContext,
            plan,
            stock,
            persisted,
            transaction,
            dependencies,
            cancellationToken);
    }

    private static async Task<InputResolution> ResolveInputAsync(
        ProductionReportCommand command,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var body = command.Body;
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

        var replay = await dependencies.Database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == command.TenantId && x.Operation == "production_report" && x.Key == command.IdempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            var replayOrder = await ProductionOrderQueries.FindAsync(
                dependencies.Database,
                command.TenantId,
                command.ProductionOrderId,
                cancellationToken);

            if (replayOrder is not null)
            {
                await dependencies.ScopeAuthorizer.Demand(
                    ManufacturingPermissions.OrderManage,
                    replayOrder.LegalEntityId,
                    cancellationToken);

                if (hasProgress)
                {
                    await dependencies.ScopeAuthorizer.Demand(
                        ManufacturingPermissions.ProgressRecord,
                        replayOrder.LegalEntityId,
                        cancellationToken);
                }

                if (hasOutputs || hasScrap || hasConsumptions)
                {
                    await dependencies.ScopeAuthorizer.Demand(
                        ManufacturingPermissions.ConsumptionRecord,
                        replayOrder.LegalEntityId,
                        cancellationToken);
                }
            }

            return new ReplayedInput(await ProductionReportQueries.ViewAsync(
                dependencies.Database,
                command.TenantId,
                command.ProductionOrderId,
                replay.ResourceId,
                cancellationToken));
        }

        var reportedAt = (body.ReportedAt ?? command.Now).ToUniversalTime();

        return new AcceptedInput(new ReportInput(
            body,
            hasProgress,
            hasOutputs,
            hasScrap,
            hasConsumptions,
            consumptionPayloads,
            reportedAt));
    }

    private static async Task<ReportContext> ResolveReportContextAsync(
        ProductionReportCommand command,
        ReportInput input,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var database = dependencies.Database;
        var body = input.Body;
        var order = await ProductionOrderQueries.LockAsync(
                database,
                command.TenantId,
                command.ProductionOrderId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await dependencies.ScopeAuthorizer.Demand(
            ManufacturingPermissions.OrderManage,
            order.LegalEntityId,
            cancellationToken);

        if (input.HasProgress)
        {
            await dependencies.ScopeAuthorizer.Demand(
                ManufacturingPermissions.ProgressRecord,
                order.LegalEntityId,
                cancellationToken);
        }

        if (input.HasOutputs || input.HasScrap || input.HasConsumptions)
        {
            await dependencies.ScopeAuthorizer.Demand(
                ManufacturingPermissions.ConsumptionRecord,
                order.LegalEntityId,
                cancellationToken);
        }

        if (order.Status is not (ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot record production.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        if (string.Equals(order.Status, ProductionOrderStatuses.Released, StringComparison.Ordinal))
        {
            await ProductionOrderValidation.EnsureStartAllowedAsync(
                database,
                dependencies.Availability,
                dependencies.QualityGate,
                order,
                cancellationToken);
        }

        var operations = await ProductionOrderQueries.LockOperationsAsync(database, command.TenantId, order.Id, cancellationToken);
        var operationBySequence = operations.ToDictionary(x => x.Sequence);
        var materials = await ProductionOrderQueries.LockMaterialsAsync(database, command.TenantId, order.Id, cancellationToken);

        var reportId = ManufacturingRequest.DeterministicId(
            command.TenantId,
            $"production-report:{order.Id}:{command.IdempotencyKey}");

        var snapshot = ProductionDefinitionSnapshots.Parse(
            order.DefinitionSnapshot
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_SNAPSHOT_INVALID,
                "A released production order carries no definition revision."));
        var entity = await dependencies.LegalEntities.Get(order.LegalEntityId, cancellationToken);
        var businessDate = Format.BusinessDate(entity.TimeZone, input.ReportedAt);
        var reportedAtReason = Format.Text(body.ReportedAtReason, "reportedAtReason", 500, false);
        var progressOverrideReason = Format.Text(body.ProgressOverrideReason, "progressOverrideReason", 500, false);

        if (businessDate < order.PlannedStart || businessDate > order.PlannedFinish)
        {
            if (reportedAtReason.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REPORT_DATE_OUT_OF_BOUNDS,
                    "The reported date is outside the production order's planned dates.",
                    new Dictionary<string, string>
                    {
                        ["reportedAt"] = $"Between {order.PlannedStart:yyyy-MM-dd} and {order.PlannedFinish:yyyy-MM-dd}, or supply reportedAtReason."
                    });
            }
        }

        ProductionOrderOperation? reportedOperation = null;
        decimal? laborMinutes = null;
        decimal? machineMinutes = null;
        decimal? laborRate = null;
        decimal? machineRate = null;
        decimal? overheadPercentage = null;
        decimal? startedQuantity = null;
        decimal? completedQuantity = null;
        decimal? rejectedQuantity = null;
        var sequenceOverrideUsed = false;
        var progressOverrideUsed = false;

        if (!input.HasProgress && (body.LaborMinutes is not null || body.MachineMinutes is not null))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Actual labor and machine minutes require operation progress facts.",
                new Dictionary<string, string> { ["laborMinutes"] = "Report progress with the actual minutes." });
        }

        if (input.HasProgress)
        {
            if (body.OperationSequence is not { } sequence || !operationBySequence.TryGetValue(sequence, out var operation))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The operation sequence does not belong to this production order.",
                    new Dictionary<string, string>
                    {
                        ["operationSequence"] = (body.OperationSequence ?? 0).ToString(CultureInfo.InvariantCulture)
                    });
            }

            var incompletePredecessors = operations
                .Where(x => x.Sequence < operation.Sequence
                    && !string.Equals(x.Status, OperationStatuses.Completed, StringComparison.Ordinal))
                .OrderBy(x => x.Sequence)
                .ToList();

            if (incompletePredecessors.Count > 0)
            {
                var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["operationSequence"] = $"Operation {operation.Sequence} requires predecessor operations {string.Join(", ", incompletePredecessors.Select(x => x.Sequence.ToString(CultureInfo.InvariantCulture)))} to be completed first, or manufacturing.operation.override with a reason."
                };

                foreach (var predecessor in incompletePredecessors)
                {
                    fields[$"operations.{predecessor.Sequence.ToString(CultureInfo.InvariantCulture)}.status"] = predecessor.Status;
                }

                if (!await dependencies.ScopeAuthorizer.Allows(
                        ManufacturingPermissions.OperationOverride,
                        order.LegalEntityId,
                        cancellationToken))
                {
                    throw new Rejection(
                        ManufacturingRejectionCodes.OperationSequenceInvalid,
                        $"Operation {operation.Sequence} cannot record progress before its predecessors are completed.",
                        fields);
                }

                if (progressOverrideReason.Length == 0)
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OPERATION_OVERRIDE_REASON_REQUIRED,
                        "Overriding operation sequence order requires a reason.",
                        new Dictionary<string, string> { ["progressOverrideReason"] = "Required." });
                }

                sequenceOverrideUsed = true;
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

            var decreases = startedQuantity < operation.StartedQuantity
                || completedQuantity < operation.CompletedQuantity
                || rejectedQuantity < operation.RejectedQuantity;
            var inconsistent = startedQuantity < completedQuantity + rejectedQuantity;

            if (decreases || inconsistent)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_OPERATION_QUANTITY_INVALID,
                    "Operation quantities must not decrease and started must cover completed plus rejected.",
                    new Dictionary<string, string>
                    {
                        ["startedQuantity"] = startedQuantity.Value.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["completedQuantity"] = completedQuantity.Value.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["rejectedQuantity"] = rejectedQuantity.Value.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (startedQuantity > order.PlannedQuantity)
            {
                if (!await dependencies.ScopeAuthorizer.Allows(
                        ManufacturingPermissions.OperationOverride,
                        order.LegalEntityId,
                        cancellationToken))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OVERRIDE_FORBIDDEN,
                        "Operation progress above the planned quantity requires manufacturing.operation.override.",
                        new Dictionary<string, string>
                        {
                            ["startedQuantity"] = $"At most {Format.QuantityValue(order.PlannedQuantity)} {order.Uom} without manufacturing.operation.override."
                        });
                }

                if (progressOverrideReason.Length == 0)
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OPERATION_OVERRIDE_REASON_REQUIRED,
                        "Overriding the planned operation quantity requires a reason.",
                        new Dictionary<string, string> { ["progressOverrideReason"] = "Required." });
                }

                progressOverrideUsed = true;
            }

            var rate = await WorkCenterQueries.RateForAsync(
                database,
                command.TenantId,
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

        return new ReportContext(
            order,
            operations,
            operationBySequence,
            materials,
            reportId,
            snapshot,
            businessDate,
            entity.TimeZone,
            reportedOperation,
            laborMinutes,
            machineMinutes,
            laborRate,
            machineRate,
            overheadPercentage,
            startedQuantity,
            completedQuantity,
            rejectedQuantity,
            reportedAtReason.Length == 0 ? null : reportedAtReason,
            progressOverrideReason.Length == 0 ? null : progressOverrideReason,
            sequenceOverrideUsed,
            progressOverrideUsed);
    }

    private static async Task<OutputScrapPlan> PlanOutputsAndScrapAsync(
        ProductionReportCommand command,
        ReportInput input,
        ReportContext context,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var order = context.Order;
        var body = input.Body;
        var outputs = new List<PreparedOutput>();
        var outputLines = context.Snapshot.Lines
            .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            .ToList();

        if (input.HasOutputs)
        {
            var seenOutputItems = new HashSet<Guid>();
            var seenOutputLots = new HashSet<Guid>();
            var seenOutputSerials = new HashSet<Guid>();
            var seenOutputLotCodes = new HashSet<string>(StringComparer.Ordinal);

            for (var index = 0; index < body.Outputs!.Count; index++)
            {
                var line = body.Outputs[index];

                if (!seenOutputItems.Add(line.ItemId))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OUTPUT_LINE_DUPLICATE,
                        "An output item appears more than once in the report.",
                        new Dictionary<string, string> { [$"outputs.{index}.itemId"] = "Duplicate output item." });
                }

                if (line.LotId is { } outputLotId && !seenOutputLots.Add(outputLotId))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OUTPUT_CONFLICT,
                        "An output lot appears on more than one output line.",
                        new Dictionary<string, string> { [$"outputs.{index}.lotId"] = "Duplicate output lot." });
                }

                if (line.SerialId is { } outputSerialId && !seenOutputSerials.Add(outputSerialId))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OUTPUT_CONFLICT,
                        "An output serial appears on more than one output line.",
                        new Dictionary<string, string> { [$"outputs.{index}.serialId"] = "Duplicate output serial." });
                }

                if (!string.IsNullOrWhiteSpace(line.LotCode) && !seenOutputLotCodes.Add(line.LotCode.Trim()))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OUTPUT_CONFLICT,
                        "An output lot code appears on more than one output line.",
                        new Dictionary<string, string> { [$"outputs.{index}.lotCode"] = "Duplicate output lot code." });
                }

                if (line.WarehouseId == Guid.Empty || line.StorageLocationId == Guid.Empty)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A warehouse and a storage location are required on every output line.",
                        new Dictionary<string, string>
                        {
                            [$"outputs.{index}.warehouseId"] = "Required.",
                            [$"outputs.{index}.storageLocationId"] = "Required."
                        });
                }

                var item = await ManufacturingItems.EnsureItemAsync(dependencies.Items, command.TenantId, line.ItemId, cancellationToken);
                var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"outputs.{index}.quantity");
                var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                    dependencies.UomConverter,
                    command.TenantId,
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
                            if (!await dependencies.ScopeAuthorizer.Allows(
                                    ManufacturingPermissions.OperationOverride,
                                    order.LegalEntityId,
                                    cancellationToken))
                            {
                                throw new Rejection(
                                    RejectionCodes.MANUFACTURING_OVERRIDE_FORBIDDEN,
                                    "Overriding the planned output yield requires manufacturing.operation.override.",
                                    new Dictionary<string, string>
                                    {
                                        [$"outputs.{index}.plannedOutputPercentage"] = plannedPercentage.ToString("0.0000", CultureInfo.InvariantCulture)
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
                    dependencies.InspectionGate,
                    line.ItemId,
                    order.LegalEntityId,
                    cancellationToken);

                var lotCode = string.IsNullOrWhiteSpace(line.LotCode) ? null : line.LotCode.Trim();
                var lotExpiresAt = line.LotExpiresAt
                    ?? (lotId is null && lotCode is not null && item.ShelfLifeDays is { } shelfLifeDays
                        ? Format.ShelfLifeExpiry(context.TimeZone, context.BusinessDate, shelfLifeDays)
                        : null);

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
                    lotCode,
                    lotExpiresAt,
                    string.IsNullOrWhiteSpace(line.SerialCode) ? null : line.SerialCode.Trim()));
            }
        }

        if (outputs.Count > 0)
        {
            var reversedReportIds = dependencies.Database.ProductionReportReversals
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId && x.ProductionOrderId == order.Id)
                .Select(x => x.OriginalReportId);
            var priorOutputs = await dependencies.Database.ProductionReportOutputs
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId
                    && x.ProductionOrderId == order.Id
                    && !reversedReportIds.Contains(x.ReportId))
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
                            ["outputQuantity"] = cumulative.ToString("0.000000", CultureInfo.InvariantCulture)
                        });
                }
            }
        }

        var scrapRecords = new List<ScrapRecord>();

        async Task PrepareScrapAsync(ProductionScrapPayload payload, string kind, int index, string field)
        {
            if (!context.OperationBySequence.ContainsKey(payload.OperationSequence))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The scrap operation sequence does not belong to this production order.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.{index}.operationSequence"] = payload.OperationSequence.ToString(CultureInfo.InvariantCulture)
                    });
            }

            var scrapItem = await ManufacturingItems.EnsureItemAsync(dependencies.Items, command.TenantId, payload.ItemId, cancellationToken);
            var quantity = ManufacturingFormat.ParseQuantity(payload.Quantity, $"{field}.{index}.quantity");
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                dependencies.UomConverter,
                command.TenantId,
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
                TenantId = command.TenantId,
                ReportId = context.ReportId,
                ProductionOrderId = order.Id,
                OperationSequence = payload.OperationSequence,
                ItemId = scrapItem.ItemId,
                Quantity = baseQuantity,
                Uom = scrapItem.BaseUom,
                Kind = kind,
                ReasonCode = reason,
                Note = note.Length == 0 ? null : note,
                CreatedAt = command.Now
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

        return new OutputScrapPlan(outputs, scrapRecords);
    }

    private static async Task<ConsumptionStockPlan> ConsumeMaterialsAndPostStockAsync(
        ProductionReportCommand command,
        ReportInput input,
        ReportContext context,
        OutputScrapPlan plan,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var body = input.Body;
        var order = context.Order;
        var consumptionDrafts = new List<ConsumptionDraft>();
        var consumptionDraftByMaterial = new Dictionary<Guid, int>();

        if (input.ConsumptionPayloads.Count > 0)
        {
            for (var index = 0; index < input.ConsumptionPayloads.Count; index++)
            {
                var payload = input.ConsumptionPayloads[index];
                var field = $"consumptions.{index}";

                if (payload.OperationSequence is not { } sequence || sequence <= 0)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "Every consumption line requires an operation sequence.",
                        new Dictionary<string, string> { [$"{field}.operationSequence"] = "Required." });
                }

                if (!context.OperationBySequence.ContainsKey(sequence))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "The consumption operation sequence does not belong to this production order.",
                        new Dictionary<string, string>
                        {
                            [$"{field}.operationSequence"] = sequence.ToString(CultureInfo.InvariantCulture)
                        });
                }

                var material = ProductionStockResolution.ResolveMaterialLine(
                    context.Materials,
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
                            [$"{field}.storageLocationId"] = "Required."
                        });
                }

                var quantity = ManufacturingFormat.ParseQuantity(payload.Quantity, $"{field}.quantity");
                var item = await ManufacturingItems.EnsureItemAsync(dependencies.Items, command.TenantId, material.ItemId, cancellationToken);
                var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                    dependencies.UomConverter,
                    command.TenantId,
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

        if (plan.Outputs.Count > 0)
        {
            var reportedOrderOutput = Amounts.RoundQuantity(plan.Outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
            var cumulativeOutput = Amounts.RoundQuantity(order.OutputQuantity + reportedOrderOutput);
            var backflushSequence = body.OperationSequence
                ?? context.Operations.OrderBy(x => x.Sequence).Select(x => (int?)x.Sequence).FirstOrDefault();

            foreach (var material in context.Materials.Where(x => string.Equals(x.IssuePolicy, IssuePolicies.Backflush, StringComparison.Ordinal)))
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
                        Quantity = Amounts.RoundQuantity(existing.Quantity + incremental)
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
        var consumptionUnitCosts = new Dictionary<Guid, decimal?>();

        if (consumptionDrafts.Count > 0)
        {
            var activeReservations = (await dependencies.Reservations.GetActiveByDemand(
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

                var backflush = string.Equals(draft.Material.IssuePolicy, IssuePolicies.Backflush, StringComparison.Ordinal);
                var movementQuantity = 0m;
                var enforceIssuedLimit = !backflush;

                if (backflush)
                {
                    var issuedAvailable = Amounts.RoundQuantity(Math.Max(0m, draft.Material.IssuedQuantity - draft.Material.ConsumedQuantity));
                    movementQuantity = Amounts.RoundQuantity(Math.Max(0m, draft.Quantity - issuedAvailable));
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
                    dependencies.ScopeAuthorizer,
                    dependencies.Items,
                    dependencies.Warehouses,
                    dependencies.Tracking,
                    isIssue: false,
                    enforceIssuedLimit,
                    movementQuantity,
                    cancellationToken));
            }

            var stockLines = preparedConsumptions
                .SelectMany(x => x.MovementLines)
                .ToList();

            if (stockLines.Count > 0)
            {
                consumptionMovement = await dependencies.StockMovements.PostProductionIssue(
                    new StockMovementRequest(
                        $"production-consumption:{order.Id}:{context.ReportId}",
                        order.LegalEntityId,
                        new DocumentReference("Manufacturing", "production_order", order.Id)
                        {
                            DocumentNumber = order.OrderNumber,
                            Version = order.Version
                        },
                        stockLines),
                    cancellationToken);
            }

            if (consumptionMovement is not null)
            {
                var movementIndex = 0;

                foreach (var prepared in preparedConsumptions)
                {
                    var lineCount = prepared.MovementLines.Count;

                    if (lineCount > 0)
                    {
                        consumptionUnitCosts[prepared.Material.Id] = AverageUnitCost(
                            consumptionMovement,
                            movementIndex,
                            lineCount);
                    }

                    movementIndex += lineCount;
                }
            }
        }

        var outputUnitCosts = new Dictionary<Guid, decimal?>();
        StockMovement? movement = null;

        if (plan.Outputs.Count > 0)
        {
            var reversedReportIds = dependencies.Database.ProductionReportReversals
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId && x.ProductionOrderId == order.Id)
                .Select(x => x.OriginalReportId);
            var priorConsumptions = await dependencies.Database.ProductionReportConsumptions
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId
                    && x.ProductionOrderId == order.Id
                    && x.LotId != null
                    && !reversedReportIds.Contains(x.ReportId))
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

            var priorReports = await dependencies.Database.ProductionReports
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId
                    && x.ProductionOrderId == order.Id
                    && !reversedReportIds.Contains(x.Id))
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
                context.LaborMinutes,
                context.LaborRate,
                context.MachineMinutes,
                context.MachineRate,
                context.OverheadPercentage);

            var accumulatedWipValue = Amounts.RoundMoney(
                priorMaterialValue
                + (consumptionMovement?.TotalValue ?? 0m)
                + priorConversionValue
                + currentConversion.Total);

            var priorOutputs = await dependencies.Database.ProductionReportOutputs
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId
                    && x.ProductionOrderId == order.Id
                    && !reversedReportIds.Contains(x.ReportId))
                .GroupBy(x => x.ItemId)
                .Select(group => new { ItemId = group.Key, Quantity = group.Sum(x => x.Quantity) })
                .ToListAsync(cancellationToken);

            var cumulativeOutputQuantityByItem = priorOutputs.ToDictionary(
                x => x.ItemId,
                x => Amounts.RoundQuantity(x.Quantity));

            foreach (var group in plan.Outputs.GroupBy(x => x.ItemId))
            {
                cumulativeOutputQuantityByItem[group.Key] = Amounts.RoundQuantity(
                    cumulativeOutputQuantityByItem.GetValueOrDefault(group.Key) + group.Sum(x => x.Quantity));
            }

            var allocationByItem = new Dictionary<Guid, decimal>();

            if (string.Equals(order.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal))
            {
                allocationByItem[order.OutputItemId] = 100m;
            }
            else
            {
                foreach (var group in context.Snapshot.Lines
                    .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
                    .GroupBy(x => x.ItemId))
                {
                    allocationByItem[group.Key] = group.Sum(x =>
                        ProductionAllocations.Effective(x.AllocationPercentage, x.OutputType));
                }
            }

            foreach (var itemId in plan.Outputs.Select(x => x.ItemId).Distinct())
            {
                if (!allocationByItem.ContainsKey(itemId))
                {
                    allocationByItem[itemId] = itemId == order.OutputItemId ? 100m : 0m;
                }
            }

            var allocatedValueByItem = new Dictionary<Guid, decimal>();

            foreach (var allocation in allocationByItem)
            {
                if (cumulativeOutputQuantityByItem.GetValueOrDefault(allocation.Key) <= 0m)
                {
                    continue;
                }

                allocatedValueByItem[allocation.Key] = Amounts.RoundMoney(
                    accumulatedWipValue * allocation.Value / 100m);
            }

            if (allocatedValueByItem.ContainsKey(order.OutputItemId))
            {
                var otherAllocatedValue = allocatedValueByItem
                    .Where(x => x.Key != order.OutputItemId)
                    .Sum(x => x.Value);
                allocatedValueByItem[order.OutputItemId] = Math.Max(0m,
                    Amounts.RoundMoney(accumulatedWipValue - otherAllocatedValue));
            }

            foreach (var allocation in allocatedValueByItem)
            {
                var cumulativeQuantity = cumulativeOutputQuantityByItem.GetValueOrDefault(allocation.Key);
                outputUnitCosts[allocation.Key] = cumulativeQuantity > 0m
                    ? Math.Round(allocation.Value / cumulativeQuantity, 6, MidpointRounding.AwayFromZero)
                    : null;
            }

            movement = await dependencies.StockMovements.PostProductionOutput(
                new StockMovementRequest(
                    $"production-output:{order.Id}:{context.ReportId}",
                    order.LegalEntityId,
                    new DocumentReference("Manufacturing", "production_order", order.Id)
                    {
                        DocumentNumber = order.OrderNumber,
                        Version = order.Version
                    },
                    plan.Outputs
                        .Select(x => new StockMovementLine(
                            x.ItemId,
                            x.Quantity,
                            x.Uom,
                            x.WarehouseId,
                            x.StorageLocationId,
                            outputUnitCosts.GetValueOrDefault(x.ItemId),
                            x.LotId,
                            x.SerialId,
                            parentLotConsumptions,
                            x.LotCode,
                            x.LotExpiresAt,
                            x.SerialCode))
                        .ToList()),
                cancellationToken);
        }

        return new ConsumptionStockPlan(
            preparedConsumptions,
            consumptionMovement,
            movement,
            consumptionUnitCosts,
            outputUnitCosts);
    }

    private static async Task<PersistedReport> PersistReportAndAccountingAsync(
        ProductionReportCommand command,
        ReportInput input,
        ReportContext context,
        OutputScrapPlan plan,
        ConsumptionStockPlan stock,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var order = context.Order;
        var report = new ProductionReport
        {
            Id = context.ReportId,
            TenantId = command.TenantId,
            ProductionOrderId = order.Id,
            ReportType = ProductionReportTypes.Production,
            ReportNumber = stock.Movement?.DocumentNumber ?? stock.ConsumptionMovement?.DocumentNumber,
            OperationSequence = input.Body.OperationSequence,
            WorkCenterId = context.ReportedOperation?.WorkCenterId,
            StartedQuantity = context.StartedQuantity,
            CompletedQuantity = context.CompletedQuantity,
            RejectedQuantity = context.RejectedQuantity,
            LaborMinutes = context.LaborMinutes,
            MachineMinutes = context.MachineMinutes,
            LaborRatePerHour = context.LaborRate,
            MachineRatePerHour = context.MachineRate,
            OverheadPercentage = context.OverheadPercentage,
            MovementValue = stock.Movement?.TotalValue,
            ConsumptionValue = stock.ConsumptionMovement?.TotalValue,
            Currency = stock.Movement?.Currency ?? stock.ConsumptionMovement?.Currency,
            ReportedBy = command.UserId,
            ReportedAt = input.ReportedAt,
            CreatedAt = command.Now
        };

        var consumptionRecords = new List<ProductionReportConsumption>(stock.PreparedConsumptions.Count);

        foreach (var entry in stock.PreparedConsumptions)
        {
            var material = entry.Material;

            consumptionRecords.Add(new ProductionReportConsumption
            {
                Id = Guid.NewGuid(),
                TenantId = command.TenantId,
                ReportId = report.Id,
                ProductionOrderId = order.Id,
                MaterialLineId = material.Id,
                OperationSequence = entry.OperationSequence,
                ItemId = material.ItemId,
                LotId = entry.LotId,
                SerialId = entry.SerialId,
                WarehouseId = entry.WarehouseId == Guid.Empty ? null : entry.WarehouseId,
                StorageLocationId = entry.StorageLocationId == Guid.Empty ? null : entry.StorageLocationId,
                Quantity = entry.Quantity,
                Uom = material.Uom,
                MovementQuantity = entry.IssuedQuantity,
                UnitCost = stock.ConsumptionUnitCosts.GetValueOrDefault(material.Id),
                PlannedQuantity = material.RequiredQuantity,
                OverConsumptionQuantity = entry.OverConsumption,
                OverrideReason = entry.OverrideReason,
                MovementReference = stock.ConsumptionMovement?.DocumentNumber ?? "",
                CreatedAt = command.Now
            });

            dependencies.Database.Entry(material).CurrentValues.SetValues(material with
            {
                IssuedQuantity = Amounts.RoundQuantity(material.IssuedQuantity + entry.IssuedQuantity),
                ConsumedQuantity = Amounts.RoundQuantity(material.ConsumedQuantity + entry.Quantity),
                OverConsumedQuantity = Amounts.RoundQuantity(
                    Math.Max(material.OverConsumedQuantity, entry.OverConsumption))
            });
        }

        var conversionValue = Amounts.RoundMoney(ProductionCosts.Of(report).Total);

        if (conversionValue > 0m)
        {
            try
            {
                await ProductionCosts.PostWipAbsorptionAsync(
                    dependencies.Accounting,
                    order,
                    report,
                    command.UserId,
                    command.CorrelationId,
                    context.BusinessDate,
                    cancellationToken);
            }
            catch (Rejection rejection)
            {
                throw new Rejection(
                    rejection.Code,
                    $"The production report WIP absorption could not be posted: {rejection.Message}");
            }
        }

        var outputRecords = new List<ProductionReportOutput>(plan.Outputs.Count);

        foreach (var pair in plan.Outputs.Select((output, index) => (output, index)))
        {
            var x = pair.output;
            var lotId = x.LotId;

            if (lotId is null && x.LotCode is not null)
            {
                var resolvedLot = await dependencies.Tracking.ResolveLot(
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
                var resolvedSerial = await dependencies.Tracking.ResolveSerial(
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
                TenantId = command.TenantId,
                ReportId = context.ReportId,
                ProductionOrderId = order.Id,
                LineNumber = pair.index + 1,
                ItemId = x.ItemId,
                LotId = lotId,
                SerialId = serialId,
                WarehouseId = x.WarehouseId,
                StorageLocationId = x.StorageLocationId,
                Quantity = x.Quantity,
                Uom = x.Uom,
                UnitCost = stock.OutputUnitCosts.GetValueOrDefault(x.ItemId),
                PlannedOutputPercentage = x.PlannedOutputPercentage,
                YieldPercentage = x.YieldPercentage,
                QualityStatus = x.QualityStatus,
                MovementReference = stock.Movement?.DocumentNumber ?? "",
                CreatedAt = command.Now
            });
        }

        var outputQuantity = Amounts.RoundQuantity(
            plan.Outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var scrapQuantity = Amounts.RoundQuantity(
            plan.ScrapRecords
                .Where(x => x.Kind == ScrapKinds.Scrap
                    && x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var lossQuantity = Amounts.RoundQuantity(
            plan.ScrapRecords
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
            UpdatedAt = command.Now
        };

        dependencies.Database.Entry(order).CurrentValues.SetValues(updated);

        if (context.ReportedOperation is { } reportedOperation)
        {
            var completed = context.CompletedQuantity!.Value + context.RejectedQuantity!.Value >= order.PlannedQuantity;
            var status = completed
                ? OperationStatuses.Completed
                : OperationStatuses.InProgress;

            dependencies.Database.Entry(reportedOperation).CurrentValues.SetValues(reportedOperation with
            {
                StartedQuantity = context.StartedQuantity!.Value,
                CompletedQuantity = context.CompletedQuantity!.Value,
                RejectedQuantity = context.RejectedQuantity!.Value,
                Status = status,
                StartedAt = reportedOperation.StartedAt ?? input.ReportedAt,
                CompletedAt = completed
                    ? reportedOperation.CompletedAt ?? input.ReportedAt
                    : reportedOperation.CompletedAt,
                OperatorUserId = reportedOperation.OperatorUserId ?? command.UserId
            });
        }

        dependencies.Database.ProductionReports.Add(report);
        dependencies.Database.ProductionReportConsumptions.AddRange(consumptionRecords);
        dependencies.Database.ProductionReportOutputs.AddRange(outputRecords);
        dependencies.Database.ScrapRecords.AddRange(plan.ScrapRecords);
        dependencies.Database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = command.TenantId,
            Operation = "production_report",
            Key = command.IdempotencyKey,
            ResourceId = report.Id,
            CreatedAt = command.Now
        });

        return new PersistedReport(report, consumptionRecords, outputRecords, updated);
    }

    private static async Task<IResult> FinalizeOutboxAuditAndResponseAsync(
        ProductionReportCommand command,
        ReportContext context,
        OutputScrapPlan plan,
        ConsumptionStockPlan stock,
        PersistedReport persisted,
        IDbContextTransaction transaction,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var order = context.Order;
        var report = persisted.Report;
        var reportEventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            dependencies.Database,
            OutboxWriter<OutboxMessage>.Create(
                command.TenantId,
                reportEventId,
                "ProductionReportRecorded",
                new
                {
                    eventId = reportEventId,
                    tenantId = command.TenantId,
                    occurredAt = command.Now,
                    productionOrderId = order.Id,
                    reportId = report.Id,
                    reportType = report.ReportType,
                    reportNumber = report.ReportNumber,
                    operationSequence = report.OperationSequence,
                    workCenterId = report.WorkCenterId,
                    startedQuantity = context.StartedQuantity,
                    completedQuantity = context.CompletedQuantity,
                    rejectedQuantity = context.RejectedQuantity,
                    reportedAtReason = context.ReportedAtReason,
                    sequenceOverride = context.SequenceOverrideUsed
                        ? context.ProgressOverrideReason
                        : null,
                    progressOverride = context.ProgressOverrideUsed
                        ? context.ProgressOverrideReason
                        : null,
                    appliedRates = context.LaborRate is null
                        ? null
                        : new
                        {
                            laborRatePerHour = context.LaborRate,
                            machineRatePerHour = context.MachineRate,
                            overheadPercentage = context.OverheadPercentage,
                            currency = stock.Movement?.Currency ?? stock.ConsumptionMovement?.Currency ?? order.Currency
                        },
                    consumptionValue = stock.ConsumptionMovement?.TotalValue,
                    consumptions = persisted.ConsumptionRecords.Select(x => new
                    {
                        x.ItemId,
                        x.MaterialLineId,
                        x.OperationSequence,
                        x.LotId,
                        x.Quantity,
                        x.Uom,
                        x.OverConsumptionQuantity,
                        x.OverrideReason
                    }),
                    outputs = persisted.OutputRecords.Select(x => new
                    {
                        x.ItemId,
                        x.LotId,
                        x.SerialId,
                        x.Quantity,
                        x.Uom,
                        x.QualityStatus
                    }),
                    scrap = plan.ScrapRecords.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.Kind,
                        x.ReasonCode,
                        x.OperationSequence
                    })
                },
                command.Now,
                command.CorrelationId));

        if (persisted.ConsumptionRecords.Count > 0)
        {
            var consumedEventId = Guid.NewGuid();

            OutboxWriter<OutboxMessage>.Add(
                dependencies.Database,
                OutboxWriter<OutboxMessage>.Create(
                    command.TenantId,
                    consumedEventId,
                    "MaterialConsumed",
                    new
                    {
                        eventId = consumedEventId,
                        tenantId = command.TenantId,
                        occurredAt = command.Now,
                        productionOrderId = order.Id,
                        consumptionId = report.Id,
                        legalEntityId = order.LegalEntityId,
                        movementReference = stock.ConsumptionMovement?.DocumentNumber,
                        valuationAmount = stock.ConsumptionMovement?.TotalValue ?? 0m,
                        currency = stock.ConsumptionMovement?.Currency ?? order.Currency,
                        lines = persisted.ConsumptionRecords.Select(x => new
                        {
                            x.ItemId,
                            x.LotId,
                            x.Quantity,
                            x.Uom,
                            x.OperationSequence,
                            x.OverConsumptionQuantity
                        })
                    },
                    command.Now,
                    command.CorrelationId));
        }

        if (stock.Movement is not null)
        {
            var outputEventId = Guid.NewGuid();

            OutboxWriter<OutboxMessage>.Add(
                dependencies.Database,
                OutboxWriter<OutboxMessage>.Create(
                    command.TenantId,
                    outputEventId,
                    "ProductionOutputRecorded",
                    new
                    {
                        eventId = outputEventId,
                        tenantId = command.TenantId,
                        occurredAt = command.Now,
                        legalEntityId = order.LegalEntityId,
                        productionOrderId = order.Id,
                        outputRecordId = report.Id,
                        stockPostingId = stock.Movement.PostingId,
                        movementReference = stock.Movement.DocumentNumber,
                        movementValue = stock.Movement.TotalValue,
                        currency = stock.Movement.Currency,
                        outputs = persisted.OutputRecords.Select(x => new
                        {
                            x.ItemId,
                            x.LotId,
                            x.SerialId,
                            x.Quantity,
                            x.Uom,
                            x.QualityStatus
                        })
                    },
                    command.Now,
                    command.CorrelationId));
        }

        if (plan.ScrapRecords.Count > 0)
        {
            var scrapEventId = Guid.NewGuid();

            OutboxWriter<OutboxMessage>.Add(
                dependencies.Database,
                OutboxWriter<OutboxMessage>.Create(
                    command.TenantId,
                    scrapEventId,
                    "ScrapRecorded",
                    new
                    {
                        eventId = scrapEventId,
                        tenantId = command.TenantId,
                        occurredAt = command.Now,
                        productionOrderId = order.Id,
                        scrapId = report.Id,
                        legalEntityId = order.LegalEntityId,
                        records = plan.ScrapRecords.Select(x => new
                        {
                            x.ItemId,
                            x.Quantity,
                            x.Uom,
                            x.Kind,
                            x.ReasonCode,
                            x.OperationSequence
                        })
                    },
                    command.Now,
                    command.CorrelationId));
        }

        try
        {
            await dependencies.Database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var existing = await dependencies.Database.IdempotencyKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == command.TenantId && x.Operation == "production_report" && x.Key == command.IdempotencyKey,
                    cancellationToken);

            if (existing is null)
            {
                throw;
            }

            return Results.Ok(await ProductionReportQueries.ViewAsync(
                dependencies.Database,
                command.TenantId,
                order.Id,
                existing.ResourceId,
                cancellationToken));
        }

        await dependencies.AuditTrail.Append(
            new AuditEntry("reported", "ProductionOrder", order.Id, order.LegalEntityId, null, new
            {
                reportId = report.Id,
                report.OperationSequence,
                startedQuantity = context.StartedQuantity,
                completedQuantity = context.CompletedQuantity,
                rejectedQuantity = context.RejectedQuantity,
                outputLines = persisted.OutputRecords.Count,
                consumptionLines = persisted.ConsumptionRecords.Count,
                scrapLines = plan.ScrapRecords.Count,
                movementReference = stock.Movement?.DocumentNumber,
                consumptionReference = stock.ConsumptionMovement?.DocumentNumber,
                reportedAtReason = context.ReportedAtReason,
                sequenceOverride = context.SequenceOverrideUsed
                    ? context.ProgressOverrideReason
                    : null,
                progressOverride = context.ProgressOverrideUsed
                    ? context.ProgressOverrideReason
                    : null
            }),
            cancellationToken);

        dependencies.HttpContext.SetVersionHeader(persisted.UpdatedOrder.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionReportQueries.View(
                report,
                order.Uom,
                order.Currency,
                persisted.ConsumptionRecords,
                persisted.OutputRecords,
                plan.ScrapRecords));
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
