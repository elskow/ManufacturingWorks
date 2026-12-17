using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionOrderLifecycle
{
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    private static decimal RequiredQuantity(ProductionOrder order, BomLine line) =>
        Amounts.RoundQuantity(
            order.PlannedQuantity * line.QuantityPerParent * (1m + line.ScrapFactor / 100m));

    private static ProductionDefinitionSnapshot ParseSnapshot(
        ProductionDefinition definition,
        ProductionDefinitionRevision revision,
        IReadOnlyList<BomLine> lines,
        IReadOnlyList<RoutingOperation> operations)
    {
        var serialized = ProductionDefinitionSnapshots.Serialize(definition.Id, revision, lines, operations);
        return ProductionDefinitionSnapshots.Parse(serialized) with
        {
            ProductionModel = definition.ProductionModel,
        };
    }
}
