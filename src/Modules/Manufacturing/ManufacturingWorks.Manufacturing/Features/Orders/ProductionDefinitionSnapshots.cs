using System.Text.Json;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionDefinitionSnapshots
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    internal static string Serialize(
        Guid definitionId,
        ProductionDefinitionRevision revision,
        IEnumerable<BomLine> lines,
        IEnumerable<RoutingOperation> operations) =>
        JsonSerializer.Serialize(
            new ProductionDefinitionSnapshot(
                definitionId,
                revision.Id,
                revision.RevisionCode,
                "",
                lines
                    .OrderBy(x => x.LineNumber)
                    .Select(x => new SnapshotLine(
                        x.LineType,
                        x.ItemId,
                        x.QuantityPerParent,
                        x.Uom,
                        x.ScrapFactor,
                        x.IssuePolicy,
                        x.PlannedYieldPercentage,
                        x.OutputType,
                        x.AllocationPercentage))
                    .ToList(),
                operations
                    .OrderBy(x => x.Sequence)
                    .Select(x => new SnapshotOperation(x.Sequence, x.WorkCenterId, x.SetupMinutes, x.RunTimeMinutesPerUnit))
                    .ToList()),
            Options);

    internal static ProductionDefinitionSnapshot Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ProductionDefinitionSnapshot>(json, Options)
                ?? throw Invalid();
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    internal static ProductionDefinitionSnapshot WithModel(ProductionDefinitionSnapshot snapshot, string productionModel) =>
        snapshot with { ProductionModel = productionModel };

    private static Rejection Invalid() =>
        new(RejectionCodes.MANUFACTURING_DEFINITION_SNAPSHOT_INVALID, "The production order carries no readable definition snapshot.");
}
