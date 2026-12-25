namespace ManufacturingWorks.Manufacturing;

internal sealed record RollupMaterialInput(
    int LineNumber,
    Guid ItemId,
    decimal QuantityPerParent,
    string Uom,
    decimal BaseQuantityPerParent,
    string BaseUom,
    decimal ScrapFactor,
    decimal? UnitCost,
    string? CostSource);

internal sealed record RollupOperationInput(
    int Sequence,
    Guid WorkCenterId,
    string WorkCenterCode,
    int SetupMinutes,
    decimal RunTimeMinutesPerUnit,
    decimal? LaborRatePerHour,
    decimal? MachineRatePerHour,
    decimal? OverheadPercentage);

internal sealed record RollupOutputInput(
    int LineNumber,
    Guid ItemId,
    string Uom,
    string OutputType,
    decimal PlannedYieldPercentage,
    decimal AllocationPercentage);

internal sealed record RollupMaterialResult(
    int LineNumber,
    Guid ItemId,
    decimal RequiredQuantity,
    string Uom,
    decimal BaseRequiredQuantity,
    string BaseUom,
    decimal ScrapFactor,
    decimal? UnitCost,
    string? CostSource,
    decimal ExtendedCost,
    bool MissingCost);

internal sealed record RollupOperationResult(
    int Sequence,
    Guid WorkCenterId,
    string WorkCenterCode,
    int SetupMinutes,
    decimal RunTimeMinutesPerUnit,
    decimal TotalMinutes,
    decimal LaborCost,
    decimal MachineCost,
    decimal OverheadCost,
    decimal TotalCost,
    bool MissingRate);

internal sealed record RollupOutputResult(
    int LineNumber,
    Guid ItemId,
    string Uom,
    string OutputType,
    decimal Quantity,
    decimal AllocationPercentage,
    decimal AllocatedCost,
    decimal UnitCost);

internal sealed record RollupResult(
    decimal BatchQuantity,
    decimal TotalMaterialCost,
    decimal TotalLaborCost,
    decimal TotalMachineCost,
    decimal TotalOverheadCost,
    decimal TotalCost,
    bool HasMissingCosts,
    IReadOnlyList<RollupMaterialResult> Materials,
    IReadOnlyList<RollupOperationResult> Operations,
    IReadOnlyList<RollupOutputResult> Outputs);

internal static class ProductionCostRollup
{
    internal static RollupResult Calculate(
        decimal batchQuantity,
        IReadOnlyList<RollupMaterialInput> materials,
        IReadOnlyList<RollupOperationInput> operations,
        IReadOnlyList<RollupOutputInput> outputs)
    {
        var materialResults = new List<RollupMaterialResult>(materials.Count);

        foreach (var material in materials)
        {
            var scrapMultiplier = 1m + material.ScrapFactor / 100m;
            var requiredQuantity = Amounts.RoundQuantity(batchQuantity * material.QuantityPerParent * scrapMultiplier);
            var baseRequiredQuantity = Amounts.RoundQuantity(batchQuantity * material.BaseQuantityPerParent * scrapMultiplier);
            var missingCost = material.UnitCost is null;
            var extendedCost = material.UnitCost is { } unitCost
                ? Amounts.RoundMoney(baseRequiredQuantity * unitCost)
                : 0m;

            materialResults.Add(new RollupMaterialResult(
                material.LineNumber,
                material.ItemId,
                requiredQuantity,
                material.Uom,
                baseRequiredQuantity,
                material.BaseUom,
                material.ScrapFactor,
                material.UnitCost,
                material.CostSource,
                extendedCost,
                missingCost));
        }

        var operationResults = new List<RollupOperationResult>(operations.Count);

        foreach (var operation in operations)
        {
            var totalMinutes = CapacityCalculator.RequiredMinutes(
                operation.SetupMinutes,
                operation.RunTimeMinutesPerUnit,
                batchQuantity);
            var missingRate = operation.LaborRatePerHour is null
                || operation.MachineRatePerHour is null
                || operation.OverheadPercentage is null;
            var cost = missingRate
                ? default
                : ProductionCosts.Of(
                    totalMinutes,
                    operation.LaborRatePerHour,
                    totalMinutes,
                    operation.MachineRatePerHour,
                    operation.OverheadPercentage);
            var laborCost = Amounts.RoundMoney(cost.Labor);
            var machineCost = Amounts.RoundMoney(cost.Machine);
            var overheadCost = Amounts.RoundMoney(cost.Overhead);
            var totalOperationCost = Amounts.RoundMoney(laborCost + machineCost + overheadCost);

            operationResults.Add(new RollupOperationResult(
                operation.Sequence,
                operation.WorkCenterId,
                operation.WorkCenterCode,
                operation.SetupMinutes,
                operation.RunTimeMinutesPerUnit,
                totalMinutes,
                laborCost,
                machineCost,
                overheadCost,
                totalOperationCost,
                missingRate));
        }

        var totalMaterialCost = Amounts.RoundMoney(materialResults.Sum(x => x.ExtendedCost));
        var totalLaborCost = Amounts.RoundMoney(operationResults.Sum(x => x.LaborCost));
        var totalMachineCost = Amounts.RoundMoney(operationResults.Sum(x => x.MachineCost));
        var totalOverheadCost = Amounts.RoundMoney(operationResults.Sum(x => x.OverheadCost));
        var totalCost = Amounts.RoundMoney(totalMaterialCost + totalLaborCost + totalMachineCost + totalOverheadCost);

        var outputResults = AllocateOutputs(batchQuantity, totalCost, outputs);
        var hasMissingCosts = materialResults.Any(x => x.MissingCost)
            || operationResults.Any(x => x.MissingRate);

        return new RollupResult(
            batchQuantity,
            totalMaterialCost,
            totalLaborCost,
            totalMachineCost,
            totalOverheadCost,
            totalCost,
            hasMissingCosts,
            materialResults,
            operationResults,
            outputResults);
    }

    private static List<RollupOutputResult> AllocateOutputs(
        decimal batchQuantity,
        decimal totalCost,
        IReadOnlyList<RollupOutputInput> outputs)
    {
        if (outputs.Count == 0)
        {
            return [];
        }

        var mainIndex = -1;

        for (var index = 0; index < outputs.Count; index++)
        {
            if (string.Equals(outputs[index].OutputType, OutputTypes.Main, StringComparison.Ordinal))
            {
                mainIndex = index;
                break;
            }
        }

        if (mainIndex < 0)
        {
            mainIndex = 0;
        }

        var allocated = new decimal[outputs.Count];
        var sumOther = 0m;

        for (var index = 0; index < outputs.Count; index++)
        {
            if (index == mainIndex)
            {
                continue;
            }

            allocated[index] = Amounts.RoundMoney(totalCost * outputs[index].AllocationPercentage / 100m);
            sumOther = Amounts.RoundMoney(sumOther + allocated[index]);
        }

        allocated[mainIndex] = Amounts.RoundMoney(totalCost - sumOther);

        var results = new List<RollupOutputResult>(outputs.Count);

        for (var index = 0; index < outputs.Count; index++)
        {
            var output = outputs[index];
            var outputQuantity = Amounts.RoundQuantity(batchQuantity * output.PlannedYieldPercentage / 100m);
            var allocatedCost = allocated[index];
            var unitCost = outputQuantity > 0m
                ? Math.Round(allocatedCost / outputQuantity, 6, MidpointRounding.AwayFromZero)
                : 0m;

            results.Add(new RollupOutputResult(
                output.LineNumber,
                output.ItemId,
                output.Uom,
                output.OutputType,
                outputQuantity,
                output.AllocationPercentage,
                allocatedCost,
                unitCost));
        }

        return results;
    }
}
