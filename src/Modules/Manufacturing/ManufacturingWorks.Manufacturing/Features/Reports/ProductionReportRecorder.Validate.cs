using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionReportRecorder
{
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
                "status",
                order.Status);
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
                    "reportedAt",
                    $"Between {order.PlannedStart:yyyy-MM-dd} and {order.PlannedFinish:yyyy-MM-dd}, or supply reportedAtReason.");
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
                "laborMinutes",
                "Report progress with the actual minutes.");
        }

        if (input.HasProgress)
        {
            if (body.OperationSequence is not { } sequence || !operationBySequence.TryGetValue(sequence, out var operation))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The operation sequence does not belong to this production order.",
                    "operationSequence",
                    (body.OperationSequence ?? 0).ToString(CultureInfo.InvariantCulture));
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
                        "progressOverrideReason",
                        "Required.");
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
                        "startedQuantity",
                        $"At most {Format.QuantityValue(order.PlannedQuantity)} {order.Uom} without manufacturing.operation.override.");
                }

                if (progressOverrideReason.Length == 0)
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OPERATION_OVERRIDE_REASON_REQUIRED,
                        "Overriding the planned operation quantity requires a reason.",
                        "progressOverrideReason",
                        "Required.");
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
                        $"outputs.{index}.itemId",
                        "Duplicate output item.");
                }

                if (line.LotId is { } outputLotId && !seenOutputLots.Add(outputLotId))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OUTPUT_CONFLICT,
                        "An output lot appears on more than one output line.",
                        $"outputs.{index}.lotId",
                        "Duplicate output lot.");
                }

                if (line.SerialId is { } outputSerialId && !seenOutputSerials.Add(outputSerialId))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OUTPUT_CONFLICT,
                        "An output serial appears on more than one output line.",
                        $"outputs.{index}.serialId",
                        "Duplicate output serial.");
                }

                if (!string.IsNullOrWhiteSpace(line.LotCode) && !seenOutputLotCodes.Add(line.LotCode.Trim()))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_OUTPUT_CONFLICT,
                        "An output lot code appears on more than one output line.",
                        $"outputs.{index}.lotCode",
                        "Duplicate output lot code.");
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
                            $"outputs.{index}.itemId",
                            order.OutputItemId.ToString());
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
                            $"outputs.{index}.plannedOutputPercentage",
                            "100.0000.");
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
                            $"outputs.{index}.itemId",
                            line.ItemId.ToString());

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
                                    $"outputs.{index}.plannedOutputPercentage",
                                    plannedPercentage.ToString("0.0000", CultureInfo.InvariantCulture));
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
                    $"{field}.{index}.operationSequence",
                    payload.OperationSequence.ToString(CultureInfo.InvariantCulture));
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
                    $"{field}.{index}.reasonCode",
                    "Required.");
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
                field,
                "0 to 100000, at most four decimal places.");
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
