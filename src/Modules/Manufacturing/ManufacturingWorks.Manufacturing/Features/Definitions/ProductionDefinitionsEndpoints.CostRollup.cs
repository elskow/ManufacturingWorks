using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionDefinitionsEndpoints
{
    internal static async Task<IResult> CostRollup(
        Guid productionDefinitionId,
        Guid revisionId,
        decimal? quantity,
        Guid? legalEntityId,
        DateOnly? asOf,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IItemCatalog items,
        IUomConverter uomConverter,
        IItemUnitCostReader unitCosts,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var batchQuantity = Amounts.RoundQuantity(quantity ?? 1m);

        if (batchQuantity <= 0m)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_QUANTITY_INVALID,
                "quantity must be greater than zero.",
                new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
        }

        var definition = await ProductionDefinitionQueries.FindAsync(database, tenantId, productionDefinitionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production definition matches the identifier.");

        Guid entityId;

        if (definition.LegalEntityId is { } scopedEntity)
        {
            if (legalEntityId is { } requestedEntity && requestedEntity != Guid.Empty && requestedEntity != scopedEntity)
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production definition matches the legal entity.");
            }

            entityId = scopedEntity;
        }
        else
        {
            if (legalEntityId is not { } requestedEntity || requestedEntity == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "legalEntityId is required for a tenant-wide definition cost rollup.",
                    new Dictionary<string, string> { ["legalEntityId"] = "Required." });
            }

            entityId = requestedEntity;
        }

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, entityId, cancellationToken);

        var revision = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DefinitionId == definition.Id && x.Id == revisionId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No revision matches the identifier.");

        var entity = await legalEntities.Get(entityId, cancellationToken);
        var currency = entity.BaseCurrency;
        var effectiveDate = asOf ?? Format.BusinessDate(entity.TimeZone, DateTimeOffset.UtcNow);

        var lines = await ProductionDefinitionQueries.LinesAsync(database, tenantId, [revision.Id], cancellationToken);
        var operations = await ProductionDefinitionQueries.OperationsAsync(database, tenantId, [revision.Id], cancellationToken);

        var inputLines = lines
            .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Input, StringComparison.Ordinal))
            .ToList();
        var outputLines = lines
            .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            .ToList();

        var allItemIds = inputLines
            .Select(x => x.ItemId)
            .Concat(outputLines.Select(x => x.ItemId))
            .Append(definition.ItemId)
            .Distinct()
            .ToArray();
        var itemSnapshots = (await items.GetMany(tenantId, allItemIds, cancellationToken))
            .ToDictionary(x => x.ItemId);

        var inputItemIds = inputLines.Select(x => x.ItemId).Distinct().ToArray();
        var costByItem = await unitCosts.GetMany(tenantId, entityId, inputItemIds, cancellationToken);

        var materialInputs = new List<RollupMaterialInput>(inputLines.Count);

        foreach (var line in inputLines)
        {
            var item = itemSnapshots.GetValueOrDefault(line.ItemId);
            var baseUom = item?.BaseUom ?? line.Uom;
            var baseQuantityPerParent = item is null
                ? line.QuantityPerParent
                : await ManufacturingItems.BaseQuantityAsync(
                    uomConverter,
                    tenantId,
                    item,
                    line.QuantityPerParent,
                    line.Uom,
                    cancellationToken);
            var itemCost = costByItem.GetValueOrDefault(line.ItemId);

            materialInputs.Add(new RollupMaterialInput(
                line.LineNumber,
                line.ItemId,
                line.QuantityPerParent,
                line.Uom,
                baseQuantityPerParent,
                baseUom,
                line.ScrapFactor,
                itemCost?.UnitCost,
                itemCost?.Source));
        }

        var workCenterIds = operations.Select(x => x.WorkCenterId).Distinct().ToArray();
        var workCenters = workCenterIds.Length == 0
            ? new Dictionary<Guid, WorkCenter>()
            : await database.WorkCenters
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && workCenterIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, cancellationToken);
        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, workCenterIds, cancellationToken);
        var rateByCenter = rates
            .Where(x => x.EffectiveFrom <= effectiveDate && (x.EffectiveTo == null || x.EffectiveTo >= effectiveDate))
            .GroupBy(x => x.WorkCenterId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(x => x.EffectiveFrom).First());

        var operationInputs = operations
            .Select(operation =>
            {
                var center = workCenters.GetValueOrDefault(operation.WorkCenterId);
                var rate = rateByCenter.GetValueOrDefault(operation.WorkCenterId);

                return new RollupOperationInput(
                    operation.Sequence,
                    operation.WorkCenterId,
                    center?.Code ?? "",
                    operation.SetupMinutes,
                    operation.RunTimeMinutesPerUnit,
                    rate?.LaborRatePerHour,
                    rate?.MachineRatePerHour,
                    rate?.OverheadPercentage);
            })
            .ToList();

        var outputItemUom = itemSnapshots.GetValueOrDefault(definition.ItemId)?.BaseUom ?? "";
        var outputInputs = outputLines.Count > 0
            ? outputLines
                .Select(line => new RollupOutputInput(
                    line.LineNumber,
                    line.ItemId,
                    line.Uom,
                    line.OutputType ?? OutputTypes.Main,
                    line.PlannedYieldPercentage ?? 100m,
                    ProductionAllocations.Effective(line.AllocationPercentage, line.OutputType)))
                .ToList()
            :
            [
                new RollupOutputInput(
                    1,
                    definition.ItemId,
                    outputItemUom,
                    OutputTypes.Main,
                    100m,
                    100m)
            ];

        var rollup = ProductionCostRollup.Calculate(
            batchQuantity,
            materialInputs,
            operationInputs,
            outputInputs);

        return Results.Ok(new ProductionCostRollupView(
            definition.Id,
            revision.Id,
            revision.RevisionCode,
            entityId,
            effectiveDate,
            Format.Quantity(rollup.BatchQuantity, outputItemUom),
            Format.Money(rollup.TotalMaterialCost, currency),
            Format.Money(rollup.TotalLaborCost, currency),
            Format.Money(rollup.TotalMachineCost, currency),
            Format.Money(rollup.TotalOverheadCost, currency),
            Format.Money(rollup.TotalCost, currency),
            rollup.HasMissingCosts,
            rollup.Materials.Select(x => new ProductionCostRollupMaterialView(
                x.LineNumber,
                x.ItemId,
                Format.Quantity(x.RequiredQuantity, x.Uom),
                Format.Quantity(x.BaseRequiredQuantity, x.BaseUom),
                x.ScrapFactor.ToString("0.0000", CultureInfo.InvariantCulture),
                x.UnitCost is { } unitCost ? Format.Money(unitCost, currency) : null,
                x.CostSource,
                Format.Money(x.ExtendedCost, currency),
                x.MissingCost)).ToList(),
            rollup.Operations.Select(x => new ProductionCostRollupOperationView(
                x.Sequence,
                x.WorkCenterId,
                x.WorkCenterCode,
                x.SetupMinutes,
                x.RunTimeMinutesPerUnit.ToString("0.0000", CultureInfo.InvariantCulture),
                x.TotalMinutes.ToString("0.0000", CultureInfo.InvariantCulture),
                Format.Money(x.LaborCost, currency),
                Format.Money(x.MachineCost, currency),
                Format.Money(x.OverheadCost, currency),
                Format.Money(x.TotalCost, currency),
                x.MissingRate)).ToList(),
            rollup.Outputs.Select(x => new ProductionCostRollupOutputView(
                x.LineNumber,
                x.ItemId,
                x.OutputType,
                Format.Quantity(x.Quantity, x.Uom),
                ProductionAllocations.Format(x.AllocationPercentage),
                Format.Money(x.AllocatedCost, currency),
                new MoneyView(x.UnitCost.ToString("0.000000", CultureInfo.InvariantCulture), currency))).ToList()));
    }
}
