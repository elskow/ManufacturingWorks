using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal sealed record PreparedRevision(
    string RevisionCode,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    List<BomLine> Lines,
    List<RoutingOperation> Operations);

internal static class ProductionRevisionBuilder
{
    internal static async Task<PreparedRevision> PrepareAsync(
        ManufacturingDbContext database,
        IItemCatalog items,
        IUomConverter? converter,
        Guid tenantId,
        ProductionDefinition definition,
        CreateProductionDefinitionRevisionRequest body,
        Guid? excludeRevisionId,
        CancellationToken cancellationToken)
    {
        var revisionCode = Format.Text(body.RevisionCode, "revisionCode", 32, true).ToUpperInvariant();
        var effectiveFrom = Format.EnsureDate(body.EffectiveFrom, "effectiveFrom");
        var effectiveTo = body.EffectiveTo;

        if (effectiveTo is { } end && end < effectiveFrom)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "effectiveTo may not precede effectiveFrom.",
                new Dictionary<string, string> { ["effectiveTo"] = "On or after effectiveFrom." });
        }

        var duplicate = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.DefinitionId == definition.Id
                    && x.RevisionCode == revisionCode
                    && (excludeRevisionId == null || x.Id != excludeRevisionId.Value),
                cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_CODE_DUPLICATE,
                $"Revision {revisionCode} already exists for this definition.",
                new Dictionary<string, string> { ["revisionCode"] = revisionCode });
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A revision requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var lines = new List<BomLine>(body.Lines.Count);
        var lineNumber = 1;
        decimal totalYield = 0;
        var hasMainOutput = false;
        var outputItems = new HashSet<Guid>();

        foreach (var line in body.Lines)
        {
            var currentLineNumber = lineNumber;
            var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, line.ItemId, cancellationToken);
            var lineType = NormalizeLineType(line);

            if (string.Equals(lineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            {
                if (!string.Equals(definition.ProductionModel, ProductionModels.Process, StringComparison.Ordinal))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                        "Output and co-product lines belong only to a process production definition.",
                        new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}"] = "Remove the output line from a discrete definition." });
                }

                var outputType = NormalizeOutputType(line.OutputType, lineNumber);
                var yieldPercentage = ManufacturingFormat.ParsePercentage(
                    line.PlannedYieldPercentage,
                    $"lines.{currentLineNumber - 1}.plannedYieldPercentage",
                    0.0001m,
                    100m);

                if (!outputItems.Add(line.ItemId))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_YIELD_INVALID,
                        "A process definition may name an output item once.",
                        new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}.itemId"] = "Duplicate output item." });
                }

                if (string.Equals(outputType, OutputTypes.Main, StringComparison.Ordinal))
                {
                    if (line.ItemId != definition.ItemId)
                    {
                        throw new Rejection(
                            RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                            "The main output of a process definition is the definition item.",
                            new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}.itemId"] = "Use the definition item." });
                    }

                    hasMainOutput = true;
                }

                totalYield += yieldPercentage;

                lines.Add(new BomLine
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    RevisionId = Guid.Empty,
                    LineNumber = lineNumber++,
                    LineType = DefinitionLineTypes.Output,
                    ItemId = item.ItemId,
                    QuantityPerParent = 0m,
                    Uom = item.BaseUom,
                    ScrapFactor = 0m,
                    IssuePolicy = IssuePolicies.Manual,
                    PlannedYieldPercentage = yieldPercentage,
                    OutputType = outputType,
                    AllocationPercentage = ParseAllocationPercentage(line.AllocationPercentage, currentLineNumber),
                });

                continue;
            }

            if (!string.IsNullOrWhiteSpace(line.AllocationPercentage))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_ALLOCATION_INVALID,
                    "Only output lines may carry a cost allocation percentage.",
                    new Dictionary<string, string>
                    {
                        [$"lines.{currentLineNumber - 1}.allocationPercentage"] = "Remove the allocation from an input line.",
                    });
            }

            if (line.ItemId == definition.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_BOM_CYCLE_INVALID,
                    "A definition may not consume its own output item.",
                    new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}.itemId"] = "Not the definition item." });
            }

            var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"lines.{currentLineNumber - 1}.quantity");
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                converter,
                tenantId,
                item,
                quantity.Value,
                quantity.Uom,
                cancellationToken);
            var scrapFactor = ManufacturingFormat.OptionalPercentage(
                line.ScrapFactor,
                $"lines.{currentLineNumber - 1}.scrapFactor",
                0m,
                100m) ?? 0m;

            lines.Add(new BomLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RevisionId = Guid.Empty,
                LineNumber = lineNumber++,
                LineType = DefinitionLineTypes.Input,
                ItemId = item.ItemId,
                QuantityPerParent = baseQuantity,
                Uom = item.BaseUom,
                ScrapFactor = scrapFactor,
                IssuePolicy = NormalizeIssuePolicy(line.IssuePolicy, currentLineNumber),
                PlannedYieldPercentage = null,
                OutputType = null,
                AllocationPercentage = null,
            });
        }

        var outputLines = lines
            .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            .ToList();

        if (outputLines.Count == 1)
        {
            var only = outputLines[0];

            if (only.AllocationPercentage is { } supplied && Math.Abs(supplied - 100m) > 0.0001m)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_ALLOCATION_INVALID,
                    "A single output line carries the full cost allocation of 100.000000.",
                    new Dictionary<string, string>
                    {
                        [$"lines.{only.LineNumber - 1}.allocationPercentage"] = "Use 100.000000 or omit it.",
                    });
            }

            var index = lines.FindIndex(x => x.LineNumber == only.LineNumber);
            lines[index] = only with { AllocationPercentage = 100m };
        }
        else if (outputLines.Count > 1)
        {
            decimal totalAllocation = 0m;
            var allocationFields = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var output in outputLines)
            {
                if (output.AllocationPercentage is not { } allocation || allocation <= 0m)
                {
                    allocationFields[$"lines.{output.LineNumber - 1}.allocationPercentage"] = "Greater than zero.";
                    continue;
                }

                totalAllocation += allocation;
            }

            if (allocationFields.Count > 0)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_ALLOCATION_INVALID,
                    "Every output line of a multi-output revision requires a positive cost allocation percentage.",
                    allocationFields);
            }

            if (Math.Abs(totalAllocation - 100m) > 0.0001m)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_ALLOCATION_INVALID,
                    "The cost allocation percentages of output lines must total 100.000000.",
                    new Dictionary<string, string>
                    {
                        ["lines.allocationPercentage"] = totalAllocation.ToString("0.000000", CultureInfo.InvariantCulture),
                    });
            }
        }

        if (string.Equals(definition.ProductionModel, ProductionModels.Process, StringComparison.Ordinal))
        {
            if (!hasMainOutput)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_YIELD_INVALID,
                    "A process definition requires one main output line for the definition item.",
                    new Dictionary<string, string> { ["lines"] = "Main output." });
            }

            if (Amounts.RoundPercent(totalYield) != 100m)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_YIELD_INVALID,
                    "The planned yield percentages of a process definition must total 100.0000.",
                    new Dictionary<string, string>
                    {
                        ["lines.total"] = Amounts.RoundPercent(totalYield).ToString("0.0000", CultureInfo.InvariantCulture),
                    });
            }
        }
        else if (lines.All(x => !string.Equals(x.LineType, DefinitionLineTypes.Input, StringComparison.Ordinal)))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A discrete definition requires at least one component line.",
                new Dictionary<string, string> { ["lines"] = "At least one input line." });
        }

        if (body.Operations is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A revision requires at least one routing operation.",
                new Dictionary<string, string> { ["operations"] = "At least one operation." });
        }

        var workCenterIds = body.Operations.Select(x => x.WorkCenterId).Distinct().ToList();
        var workCenters = await database.WorkCenters
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && workCenterIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var operations = new List<RoutingOperation>(body.Operations.Count);
        var sequences = new HashSet<int>();
        var operationIndex = 0;

        foreach (var operation in body.Operations)
        {
            var index = operationIndex++;

            if (operation.Sequence is < 1 or > 9999)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A routing sequence lies between 1 and 9999.",
                    new Dictionary<string, string> { [$"operations.{index}.sequence"] = "1 to 9999." });
            }

            if (!sequences.Add(operation.Sequence))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_ROUTING_SEQUENCE_DUPLICATE,
                    $"Operation sequence {operation.Sequence} appears twice.",
                    new Dictionary<string, string> { [$"operations.{index}.sequence"] = "Duplicate." });
            }

            if (!workCenters.TryGetValue(operation.WorkCenterId, out var workCenter)
                || !string.Equals(workCenter.Status, DefinitionStatuses.Active, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_WORK_CENTER_SCOPE_INVALID,
                    "The routing operation names a work center that does not exist, is inactive, or lies outside the tenant.",
                    new Dictionary<string, string> { [$"operations.{index}.workCenterId"] = "An active work center." });
            }

            if (definition.LegalEntityId is { } legalEntityId && workCenter.LegalEntityId != legalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_WORK_CENTER_SCOPE_INVALID,
                    "The work center belongs to another legal entity.",
                    new Dictionary<string, string> { [$"operations.{index}.workCenterId"] = "Same legal entity." });
            }

            if (operation.SetupMinutes is < 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Setup minutes may not be negative.",
                    new Dictionary<string, string> { [$"operations.{index}.setupMinutes"] = "Not negative." });
            }

            operations.Add(new RoutingOperation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RevisionId = Guid.Empty,
                Sequence = operation.Sequence,
                WorkCenterId = operation.WorkCenterId,
                SetupMinutes = operation.SetupMinutes ?? 0,
                RunTimeMinutesPerUnit = ManufacturingFormat.ParseRunTime(
                    operation.RunTimeMinutesPerUnit,
                    $"operations.{index}.runTimeMinutesPerUnit"),
                Instructions = Format.Text(operation.Instructions, $"operations.{index}.instructions", 2000, false)
                    is { Length: > 0 } instructions
                    ? instructions
                    : null,
            });
        }

        return new PreparedRevision(revisionCode, effectiveFrom, effectiveTo, lines, operations);
    }

    private static string NormalizeLineType(ProductionLinePayload line)
    {
        var requested = line.LineType?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(requested))
        {
            return line.PlannedYieldPercentage is null && line.OutputType is null
                && string.IsNullOrWhiteSpace(line.AllocationPercentage)
                ? DefinitionLineTypes.Input
                : DefinitionLineTypes.Output;
        }

        return requested switch
        {
            DefinitionLineTypes.Input => DefinitionLineTypes.Input,
            DefinitionLineTypes.Output => DefinitionLineTypes.Output,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The line type must be input or output.",
                new Dictionary<string, string> { ["lineType"] = "input or output." }),
        };
    }

    private static decimal? ParseAllocationPercentage(string? value, int lineNumber)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            || parsed <= 0m
            || parsed > 100m)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ALLOCATION_INVALID,
                "A cost allocation percentage must be greater than zero and at most 100.",
                new Dictionary<string, string>
                {
                    [$"lines.{lineNumber - 1}.allocationPercentage"] = "Greater than 0 and at most 100.",
                });
        }

        return Math.Round(parsed, 6, MidpointRounding.AwayFromZero);
    }

    internal static string NormalizeIssuePolicy(string? value, int lineNumber)
    {
        var policy = value?.Trim().ToLowerInvariant() ?? "";

        if (policy.Length == 0)
        {
            return IssuePolicies.Manual;
        }

        return policy switch
        {
            IssuePolicies.Manual => IssuePolicies.Manual,
            IssuePolicies.Backflush => IssuePolicies.Backflush,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The issue policy must be manual or backflush.",
                new Dictionary<string, string> { [$"lines.{lineNumber - 1}.issuePolicy"] = "manual or backflush." }),
        };
    }

    private static string NormalizeOutputType(string? value, int lineNumber)
    {
        var outputType = value?.Trim().ToLowerInvariant() ?? "";

        if (outputType.Length == 0)
        {
            return OutputTypes.Main;
        }

        return outputType switch
        {
            OutputTypes.Main => OutputTypes.Main,
            OutputTypes.CoProduct => OutputTypes.CoProduct,
            OutputTypes.ByProduct => OutputTypes.ByProduct,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The output type must be main, co_product, or by_product.",
                new Dictionary<string, string>
                {
                    [$"lines.{lineNumber - 1}.outputType"] = "main, co_product, or by_product.",
                }),
        };
    }
}
