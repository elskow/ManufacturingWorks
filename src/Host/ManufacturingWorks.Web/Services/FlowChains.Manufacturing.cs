using System.Globalization;

namespace ManufacturingWorks.Web.Services;

public sealed partial class FlowChains
{
    public ChainPlan PlanProduction(ProductionOrder order)
    {
        var steps = new List<ChainStep>();

        if (WorkflowCatalog.ProductionHasReleaseStep(order.Status))
        {
            var releasePermissions = new List<string>();

            if (WorkflowCatalog.ProductionCanPlan(order.Status)) releasePermissions.Add("manufacturing.order.manage");

            if (WorkflowCatalog.ProductionCanRelease(order.Status))
                releasePermissions.Add("manufacturing.order.release");

            steps.Add(new ChainStep(
                ReleaseKey,
                UiText.T("Plan and release the order"),
                UiText.T("Plans a draft order, then releases it with reservations and its revision fixed."),
                releasePermissions));
        }

        var materialPending = order.MaterialRequirements.Any(material =>
            material.RequiredQuantity.Amount > material.ConsumedQuantity.Amount);
        var operationsPending = order.Operations.Any(operation =>
            operation.CompletedQuantity.Amount + operation.RejectedQuantity.Amount == 0);
        var outputPending = order.PlannedQuantity.Amount > order.OutputQuantity.Amount;

        steps.Add(new ChainStep(
            MaterialKey,
            UiText.T("Issue the materials"),
            UiText.T("Takes the remaining component quantity into the order."),
            materialPending ? ["manufacturing.material.request"] : []));
        steps.Add(new ChainStep(
            OperationKey,
            UiText.T("Report every operation"),
            UiText.T("Reports each operation at its planned quantity."),
            operationsPending ? ["manufacturing.progress.record"] : []));
        steps.Add(new ChainStep(
            OutputKey,
            UiText.T("Report the output"),
            UiText.T("Receives the finished quantity into stock."),
            outputPending ? ["manufacturing.consumption.record"] : []));
        steps.Add(new ChainStep(
            QualityKey,
            UiText.T("Check the output"),
            UiText.T("Stops when an inspection holds the output."),
            []));
        steps.Add(new ChainStep(
            CompleteKey,
            UiText.T("Complete the order"),
            UiText.T("Values the order and posts its variance."),
            WorkflowCatalog.ProductionIsCompleted(order.Status) || WorkflowCatalog.ProductionIsClosed(order.Status)
                ? []
                : ["manufacturing.order.complete"]));
        steps.Add(new ChainStep(
            CloseKey,
            UiText.T("Close the order"),
            UiText.T("Closes it so nothing else can post."),
            WorkflowCatalog.ProductionIsClosed(order.Status) ? [] : ["manufacturing.order.close"]));

        return new ChainPlan(
            UiText.T("Run {0}", order.OrderNumber),
            UiText.T("Takes the order from {0} to closed: release, material, operations, output, then closing.",
                Display.Label(order.Status)),
            UiText.T("Run order"),
            steps,
            PermissionsOf(steps));
    }

    public bool CanRunProductionChain(ProductionOrder order)
    {
        return WorkflowCatalog.ProductionCanRunChain(order.Status) && CanRun(PlanProduction(order));
    }

    public async Task<ChainResult> RunProductionAsync(ProductionOrder order, Func<ChainStepResult, Task> progress,
        CancellationToken cancellationToken)
    {
        var log = new StepLog(progress);

        var (po, problem) = await ReadAsync<ProductionOrder>($"production-orders/{order.Id}", cancellationToken);

        if (po is null) return await StopAsync(log, ReleaseKey, problem);

        if (WorkflowCatalog.ProductionCanRelease(po.Status))
        {
            await log.RunningAsync(ReleaseKey);

            if (WorkflowCatalog.ProductionCanPlan(po.Status))
            {
                if (!CanManageProductionOrders)
                    return await StopAsync(log, ReleaseKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        UiText.T("A planner has to plan this order before it can be released."),
                        403));

                var planned = await api.PostAsync<ProductionOrder>(
                    $"production-orders/{po.Id}/plan",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!planned.Ok || planned.Value is null) return await StopAsync(log, ReleaseKey, planned.Problem);

                po = planned.Value;
            }

            if (!CanReleaseProductionOrders)
                return await StopAsync(log, ReleaseKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("A release user has to release this order before it can run."),
                    403));

            var released = await api.PostAsync<ProductionOrder>(
                $"production-orders/{po.Id}/release",
                ifMatch: po.Version,
                cancellationToken: cancellationToken);

            if (!released.Ok || released.Value is null) return await StopAsync(log, ReleaseKey, released.Problem);

            await log.DoneAsync(ReleaseKey,
                UiText.T("{0} released on revision {1}.", released.Value.OrderNumber, released.Value.RevisionCode));
            po = released.Value;
        }
        else
        {
            await log.SkippedAsync(ReleaseKey, UiText.T("The order is already released."));
        }

        if (WorkflowCatalog.ProductionIsCompleted(po.Status))
        {
            await log.SkippedAsync(MaterialKey, UiText.T("The order is already completed."));
            await log.SkippedAsync(OperationKey, UiText.T("The order is already completed."));
            await log.SkippedAsync(OutputKey, UiText.T("The order is already completed."));
            await log.SkippedAsync(QualityKey, UiText.T("Completion already read the output stock."));
            await log.SkippedAsync(CompleteKey, UiText.T("The order is already completed."));

            return await CloseProductionAsync(log, po, cancellationToken);
        }

        if (WorkflowCatalog.ProductionIsClosed(po.Status))
        {
            await log.SkippedAsync(MaterialKey, UiText.T("The order is closed."));
            await log.SkippedAsync(OperationKey, UiText.T("The order is closed."));
            await log.SkippedAsync(OutputKey, UiText.T("The order is closed."));
            await log.SkippedAsync(QualityKey, UiText.T("The order is closed."));
            await log.SkippedAsync(CompleteKey, UiText.T("The order is closed."));
            await log.SkippedAsync(CloseKey, UiText.T("The order is already closed."));

            return log.Finished(UiText.T("{0} was already closed", po.OrderNumber));
        }

        Dictionary<Guid, Item>? itemsById = null;

        var shortfall = po.MaterialRequirements
            .Where(material => material.RequiredQuantity.Amount > material.ConsumedQuantity.Amount)
            .ToArray();

        if (shortfall.Length == 0)
        {
            await log.SkippedAsync(MaterialKey, UiText.T("Every component is fully consumed."));
        }
        else
        {
            if (!session.HasPermission("manufacturing.material.request"))
                return await StopAsync(log, MaterialKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Issuing materials requires a user with manufacturing.material.request."),
                    403));

            await log.RunningAsync(MaterialKey);

            itemsById ??= await LoadItemsAsync(cancellationToken);
            var stockBalances = await LoadStockBalancesAsync(
                po.LegalEntityId,
                shortfall.Select(material => material.ItemId).Distinct().ToArray(),
                cancellationToken);
            var lines = new List<object>();
            var consumptionLines = new List<object>();
            var operationSequence = po.Operations.OrderBy(x => x.Sequence).FirstOrDefault()?.Sequence ?? 1;

            foreach (var material in shortfall)
            {
                var item = itemsById.GetValueOrDefault(material.ItemId);

                if (item is null)
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_ITEM_MISSING",
                        UiText.T("Material line {0} points at an item that can no longer be read.",
                            material.LineNumber),
                        422));

                if (item.TrackingPolicy == "serial")
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        UiText.T("Open the Manufacturing page; serials for {0} need one code per unit.", item.Name),
                        422));

                var quantity = material.RequiredQuantity.Amount - material.ConsumedQuantity.Amount;

                var source = SelectAvailableStock(
                    stockBalances,
                    material.ItemId,
                    quantity,
                    item.TrackingPolicy == "lot");

                if (source is null)
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_STOCK_MISSING",
                        UiText.T("{0}: no available stock carries {1}.", item.Name,
                            Display.Quantity(new QuantityValue(Quantity(quantity), material.RequiredQuantity.Uom))),
                        422));

                lines.Add(new
                {
                    materialLineId = material.Id,
                    itemId = material.ItemId,
                    quantity = new { value = Quantity(quantity), uom = material.RequiredQuantity.Uom },
                    warehouseId = source.WarehouseId,
                    storageLocationId = source.StorageLocationId,
                    lotId = source.LotId
                });
                consumptionLines.Add(new
                {
                    materialLineId = material.Id,
                    itemId = material.ItemId,
                    operationSequence,
                    quantity = new { value = Quantity(quantity), uom = material.RequiredQuantity.Uom },
                    warehouseId = source.WarehouseId,
                    storageLocationId = source.StorageLocationId,
                    lotId = source.LotId
                });
            }

            var issued = await api.PostAsync<ProductionReport>(
                $"production-orders/{po.Id}/material-issue",
                new { lines },
                $"flow:production-material:{po.Id}:{po.Version}",
                po.Version,
                cancellationToken);

            if (!issued.Ok || issued.Value is null) return await StopAsync(log, MaterialKey, issued.Problem);

            var (afterIssue, issueProblem) =
                await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

            if (afterIssue is null) return await StopAsync(log, MaterialKey, issueProblem);

            var consumed = await api.PostAsync<ProductionReport>(
                $"production-orders/{po.Id}/report",
                new { consumptions = consumptionLines },
                $"flow:production-consumption:{po.Id}:{po.Version}",
                cancellationToken: cancellationToken);

            if (!consumed.Ok) return await StopAsync(log, MaterialKey, consumed.Problem);

            var (afterConsumption, consumptionProblem) =
                await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

            if (afterConsumption is null) return await StopAsync(log, MaterialKey, consumptionProblem);

            await log.DoneAsync(MaterialKey, lines.Count == 1
                ? UiText.T("{0} component issued.", lines.Count)
                : UiText.T("{0} components issued.", lines.Count));
            po = afterConsumption;
        }

        var operations = po.Operations
            .Where(operation => operation.CompletedQuantity.Amount + operation.RejectedQuantity.Amount == 0)
            .OrderBy(operation => operation.Sequence)
            .ToArray();

        if (operations.Length == 0)
        {
            await log.SkippedAsync(OperationKey, UiText.T("Every operation already carries a report."));
        }
        else
        {
            if (!session.HasPermission("manufacturing.progress.record"))
                return await StopAsync(log, OperationKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Reporting operations requires a user with manufacturing.progress.record."),
                    403));

            await log.RunningAsync(OperationKey);

            foreach (var operation in operations)
            {
                var quantity = operation.PlannedQuantity.Amount;

                var reported = await api.PostAsync<ProductionReport>(
                    $"production-orders/{po.Id}/report",
                    new
                    {
                        operationSequence = operation.Sequence,
                        startedQuantity = new { value = Quantity(quantity), uom = operation.PlannedQuantity.Uom },
                        completedQuantity = new { value = Quantity(quantity), uom = operation.PlannedQuantity.Uom }
                    },
                    $"flow:production-operation:{po.Id}:{operation.Sequence}:{po.Version}",
                    cancellationToken: cancellationToken);

                if (!reported.Ok || reported.Value is null) return await StopAsync(log, OperationKey, reported.Problem);

                var (afterReport, reportProblem) =
                    await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

                if (afterReport is null) return await StopAsync(log, OperationKey, reportProblem);

                po = afterReport;
            }

            await log.DoneAsync(OperationKey, operations.Length == 1
                ? UiText.T("{0} operation reported.", operations.Length)
                : UiText.T("{0} operations reported.", operations.Length));
        }

        var remainingOutput = po.PlannedQuantity.Amount - po.OutputQuantity.Amount;

        if (remainingOutput <= 0)
        {
            await log.SkippedAsync(OutputKey, UiText.T("The planned output is already booked."));
        }
        else
        {
            if (!session.HasPermission("manufacturing.consumption.record"))
                return await StopAsync(log, OutputKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Reporting output requires a user with manufacturing.consumption.record."),
                    403));

            await log.RunningAsync(OutputKey);

            var warehouse = await EntityWarehouseAsync(po.LegalEntityId, cancellationToken);

            if (warehouse is not { } target)
                return await StopAsync(log, OutputKey, Problem(
                    "FLOW_WAREHOUSE_MISSING",
                    UiText.T("No active warehouse with a default location exists for this legal entity."),
                    422));

            itemsById ??= await LoadItemsAsync(cancellationToken);
            var outputLines = new List<(Guid ItemId, string Uom, decimal Quantity, string? LotCode)>();

            if (po.OutputLines.Count > 0)
            {
                for (var index = 0; index < po.OutputLines.Count; index++)
                {
                    var line = po.OutputLines[index];
                    var outputItem = itemsById.GetValueOrDefault(line.ItemId);

                    if (outputItem is null)
                        return await StopAsync(log, OutputKey, Problem(
                            "FLOW_ITEM_MISSING",
                            UiText.T("An output item of this order can no longer be read."),
                            422));

                    if (outputItem.TrackingPolicy == "serial")
                        return await StopAsync(log, OutputKey, Problem(
                            "FLOW_SERIALS_REQUIRED",
                            UiText.T(
                                "Open the Manufacturing page; serial-tracked output for {0} needs one code per unit.",
                                outputItem.Name),
                            422));

                    var yieldPercentage = decimal.TryParse(
                        line.PlannedYieldPercentage,
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out var parsedYield)
                        ? parsedYield
                        : 0m;
                    var quantity = decimal.Round(
                        po.PlannedQuantity.Amount * yieldPercentage / 100m,
                        6,
                        MidpointRounding.AwayFromZero);

                    if (quantity <= 0) continue;

                    outputLines.Add((
                        line.ItemId,
                        line.Uom,
                        quantity,
                        outputItem.TrackingPolicy == "lot"
                            ? $"{po.OrderNumber}-OUT{(index == 0 ? "" : $"-{index + 1}")}"
                            : null));
                }
            }
            else
            {
                var outputItem = itemsById.GetValueOrDefault(po.OutputItemId);

                if (outputItem is null)
                    return await StopAsync(log, OutputKey, Problem(
                        "FLOW_ITEM_MISSING",
                        UiText.T("The output item of this order can no longer be read."),
                        422));

                if (outputItem.TrackingPolicy == "serial")
                    return await StopAsync(log, OutputKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        UiText.T("Open the Manufacturing page; serial-tracked output needs one code per unit."),
                        422));

                outputLines.Add((
                    po.OutputItemId,
                    po.PlannedQuantity.Uom,
                    remainingOutput,
                    outputItem.TrackingPolicy == "lot" ? $"{po.OrderNumber}-OUT" : null));
            }

            if (outputLines.Count == 0)
            {
                await log.SkippedAsync(OutputKey, UiText.T("No positive planned output lines remain."));
            }
            else
            {
                var reported = await api.PostAsync<ProductionReport>(
                    $"production-orders/{po.Id}/report",
                    new
                    {
                        outputs = outputLines
                            .Select(line => new
                            {
                                itemId = line.ItemId,
                                quantity = new { value = Quantity(line.Quantity), uom = line.Uom },
                                warehouseId = target.WarehouseId,
                                storageLocationId = target.LocationId,
                                lotCode = line.LotCode
                            })
                            .ToArray()
                    },
                    $"flow:production-output:{po.Id}:{po.Version}",
                    cancellationToken: cancellationToken);

                if (!reported.Ok || reported.Value is null) return await StopAsync(log, OutputKey, reported.Problem);

                var (afterOutput, outputProblem) =
                    await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

                if (afterOutput is null) return await StopAsync(log, OutputKey, outputProblem);

                await log.DoneAsync(
                    OutputKey,
                    outputLines.Count == 1
                        ? UiText.T("{0} output line received.", outputLines.Count)
                        : UiText.T("{0} output lines received.", outputLines.Count));
                po = afterOutput;
            }
        }

        await log.RunningAsync(QualityKey);

        var outputItemIds = po.OutputLines.Count > 0
            ? po.OutputLines.Select(line => line.ItemId).Distinct().ToArray()
            : [po.OutputItemId];
        var held = await HeldItemsAsync(po.LegalEntityId, outputItemIds, cancellationToken);

        if (held.Count > 0)
        {
            itemsById ??= await LoadItemsAsync(cancellationToken);
            var name = ItemName(itemsById, held[0]);

            return await StopAsync(log, QualityKey, Problem(
                "FLOW_QUALITY_HOLD",
                UiText.T("Quality inspection required for {0}. Open Quality to record and release it.", name),
                409));
        }

        await log.DoneAsync(QualityKey, UiText.T("The output is not held."));

        if (!WorkflowCatalog.ProductionCanComplete(po.Status))
        {
            await log.SkippedAsync(CompleteKey,
                UiText.T("The order is {0}, so it was not completed.", Display.Label(po.Status)));

            return await CloseProductionAsync(log, po, cancellationToken);
        }

        if (!CanCompleteProductionOrders)
            return await StopAsync(log, CompleteKey, Problem(
                "FLOW_PERMISSION_DENIED",
                UiText.T("Completing the order requires a user with manufacturing.order.complete."),
                403));

        await log.RunningAsync(CompleteKey);

        var completed = await api.PostAsync<ProductionOrder>(
            $"production-orders/{po.Id}/complete",
            idempotencyKey: $"flow:production-complete:{po.Id}:{po.Version}",
            ifMatch: po.Version,
            cancellationToken: cancellationToken);

        if (!completed.Ok || completed.Value is null) return await StopAsync(log, CompleteKey, completed.Problem);

        await log.DoneAsync(CompleteKey, UiText.T("The order is completed."));
        po = completed.Value;

        return await CloseProductionAsync(log, po, cancellationToken);
    }

    private async Task<ChainResult> CloseProductionAsync(StepLog log, ProductionOrder order,
        CancellationToken cancellationToken)
    {
        if (WorkflowCatalog.ProductionIsClosed(order.Status))
        {
            await log.SkippedAsync(CloseKey, UiText.T("The order is already closed."));
            return log.Finished(UiText.T("{0} was already closed", order.OrderNumber));
        }

        if (!WorkflowCatalog.ProductionIsCompleted(order.Status))
        {
            await log.SkippedAsync(CloseKey,
                UiText.T("The order is {0}, so it was not closed.", Display.Label(order.Status)));
            return log.Finished(UiText.T("{0} left {1}", order.OrderNumber,
                Display.Label(order.Status).ToLowerInvariant()));
        }

        if (!CanCloseProductionOrders)
            return await StopAsync(log, CloseKey, Problem(
                "FLOW_PERMISSION_DENIED",
                UiText.T("Closing the order requires a user with manufacturing.order.close."),
                403));

        await log.RunningAsync(CloseKey);

        var closed = await api.PostAsync<ProductionOrder>(
            $"production-orders/{order.Id}/close",
            idempotencyKey: $"flow:production-close:{order.Id}",
            ifMatch: order.Version,
            cancellationToken: cancellationToken);

        if (!closed.Ok || closed.Value is null) return await StopAsync(log, CloseKey, closed.Problem);

        await log.DoneAsync(CloseKey, UiText.T("The order is closed."));

        return log.Finished(UiText.T("{0} run · closed", closed.Value.OrderNumber));
    }
}
