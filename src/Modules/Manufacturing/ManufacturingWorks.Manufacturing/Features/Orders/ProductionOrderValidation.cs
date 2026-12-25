using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionOrderValidation
{
    internal static async Task EnsureActiveEffectiveRevisionsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        ProductionOrder order,
        CancellationToken cancellationToken)
    {
        var isProcess = string.Equals(order.ProductionModel, ProductionModels.Process, StringComparison.Ordinal);
        var revisionField = isProcess
            ? "definitionRevisionIds.formulaRevisionId"
            : "definitionRevisionIds.bomRevisionId";
        var revision = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == order.DefinitionRevisionId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The pinned definition revision does not exist.",
                new Dictionary<string, string> { [revisionField] = "Pinned revision is missing." });

        var definition = await database.ProductionDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == revision.DefinitionId,
                cancellationToken);

        if (definition is null
            || !string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal)
            || !string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal)
            || !string.Equals(definition.ProductionModel, order.ProductionModel, StringComparison.Ordinal)
            || definition.ItemId != order.OutputItemId
            || (definition.LegalEntityId is { } scoped && scoped != order.LegalEntityId))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The pinned definition and revision must be active for the order item, model, and legal entity.",
                new Dictionary<string, string>
                {
                    [revisionField] = "An active revision of the order item, model, and scope."
                });
        }

        var routingRevisionField = "definitionRevisionIds.routingRevisionId";
        ProductionDefinitionRevision? routingRevision = null;

        if (!isProcess)
        {
            var routingRevisionId = order.RoutingRevisionId ?? order.DefinitionRevisionId;
            routingRevision = routingRevisionId == revision.Id
                ? revision
                : await database.ProductionDefinitionRevisions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == routingRevisionId,
                        cancellationToken);

            if (routingRevision is null
                || routingRevision.DefinitionId != revision.DefinitionId
                || !string.Equals(routingRevision.Status, RevisionStatuses.Active, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The pinned routing revision must be active for the order definition.",
                    new Dictionary<string, string> { [routingRevisionField] = "An active routing revision." });
            }
        }

        var effectiveFields = new Dictionary<string, string>(StringComparer.Ordinal);
        RevisionEffectivity.AddFailure(effectiveFields, revisionField, revision, order.PlannedStart);

        if (routingRevision is not null && routingRevision.Id != revision.Id)
        {
            RevisionEffectivity.AddFailure(effectiveFields, routingRevisionField, routingRevision, order.PlannedStart);
        }

        if (effectiveFields.Count > 0)
        {
            throw new Rejection(
                ManufacturingRejectionCodes.RevisionNotEffective,
                "The pinned definition revisions are not effective on the planned start date.",
                effectiveFields);
        }
    }

    internal static Task EnsureStartAllowedAsync(
        ManufacturingDbContext database,
        IStockAvailabilityReader availability,
        IManufacturingQualityGate qualityGate,
        ProductionOrder order,
        CancellationToken cancellationToken) =>
        EnsureQualityAllowedAsync(
            database,
            availability,
            qualityGate,
            order,
            includeParentLot: true,
            includeNonconformances: false,
            cancellationToken);

    internal static Task EnsureNoQualityBlockAsync(
        ManufacturingDbContext database,
        IStockAvailabilityReader availability,
        IManufacturingQualityGate qualityGate,
        ProductionOrder order,
        bool includeNonconformances,
        CancellationToken cancellationToken) =>
        EnsureQualityAllowedAsync(
            database,
            availability,
            qualityGate,
            order,
            includeParentLot: false,
            includeNonconformances,
            cancellationToken);

    private static async Task EnsureQualityAllowedAsync(
        ManufacturingDbContext database,
        IStockAvailabilityReader availability,
        IManufacturingQualityGate qualityGate,
        ProductionOrder order,
        bool includeParentLot,
        bool includeNonconformances,
        CancellationToken cancellationToken)
    {
        var lotIds = new HashSet<Guid>();

        if (order.OutputLotId is { } outputLotId)
        {
            lotIds.Add(outputLotId);
        }

        if (includeParentLot && order.ParentLotId is { } parentLotId)
        {
            lotIds.Add(parentLotId);
        }

        var reportLots = await database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == order.TenantId
                && x.ProductionOrderId == order.Id
                && x.ItemId == order.OutputItemId
                && x.LotId != null)
            .Select(x => x.LotId!.Value)
            .ToListAsync(cancellationToken);

        foreach (var lotId in reportLots)
        {
            lotIds.Add(lotId);
        }

        var quality = await qualityGate.FindOpenAsync(
            new ManufacturingQualityGateQuery(
                order.TenantId,
                order.LegalEntityId,
                order.OutputItemId,
                order.Id,
                lotIds),
            cancellationToken);

        if (quality.OpenInspectionIds.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_QUALITY_HOLD_OPEN,
                "The production order has an open inspection or quality hold.",
                new Dictionary<string, string>
                {
                    ["inspectionIds"] = string.Join(", ", quality.OpenInspectionIds)
                });
        }

        if (includeNonconformances && quality.OpenNonconformanceIds.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_OPEN_NONCONFORMANCE,
                "The production order has an open nonconformance.",
                new Dictionary<string, string>
                {
                    ["nonconformanceIds"] = string.Join(", ", quality.OpenNonconformanceIds)
                });
        }

        if (lotIds.Count == 0)
        {
            return;
        }

        var rows = await availability.GetMany(
            order.LegalEntityId,
            [order.OutputItemId],
            cancellationToken);
        var (qualityHeld, blocked) = SumHeldAndBlocked(
            rows,
            x => x.ItemId == order.OutputItemId && x.LotId is { } lotId && lotIds.Contains(lotId));

        EnsureNotHeldOrBlocked(qualityHeld, blocked);
    }

    internal static (decimal QualityHeld, decimal Blocked) SumHeldAndBlocked(
        IEnumerable<StockAvailability> rows,
        Func<StockAvailability, bool> predicate)
    {
        var qualityHeld = 0m;
        var blocked = 0m;

        foreach (var row in rows)
        {
            if (!predicate(row))
            {
                continue;
            }

            qualityHeld += row.QualityHeld;
            blocked += row.Blocked;
        }

        return (qualityHeld, blocked);
    }

    internal static void EnsureNotHeldOrBlocked(decimal qualityHeld, decimal blocked)
    {
        if (qualityHeld > 0m || blocked > 0m)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_QUALITY_HOLD_OPEN,
                "The production order output still has quality-held or blocked stock.",
                new Dictionary<string, string>
                {
                    ["qualityHeld"] = Format.QuantityValue(qualityHeld),
                    ["blocked"] = Format.QuantityValue(blocked)
                });
        }
    }
}
