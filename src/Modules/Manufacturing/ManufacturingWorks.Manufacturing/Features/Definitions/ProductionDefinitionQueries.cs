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

internal static class ProductionDefinitionQueries
{
    internal static Task<ProductionDefinition?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        CancellationToken cancellationToken) =>
        database.ProductionDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == definitionId, cancellationToken);

    internal static async Task<ProductionDefinition?> LockAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.production_definitions
            WHERE tenant_id = {tenantId} AND id = {definitionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.ProductionDefinitions
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == definitionId, cancellationToken);
    }

    internal static async Task<ProductionDefinitionRevision?> LockRevisionAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.production_definition_revisions
            WHERE tenant_id = {tenantId} AND definition_id = {definitionId} AND id = {revisionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.ProductionDefinitionRevisions
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DefinitionId == definitionId && x.Id == revisionId,
                cancellationToken);
    }

    internal static Task<List<ProductionDefinitionRevision>> RevisionsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        CancellationToken cancellationToken) =>
        database.ProductionDefinitionRevisions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DefinitionId == definitionId)
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);

    internal static Task<List<BomLine>> LinesAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> revisionIds,
        CancellationToken cancellationToken) =>
        revisionIds.Count == 0
            ? Task.FromResult(new List<BomLine>())
            : database.BomLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.RevisionId))
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);

    internal static Task<List<RoutingOperation>> OperationsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> revisionIds,
        CancellationToken cancellationToken) =>
        revisionIds.Count == 0
            ? Task.FromResult(new List<RoutingOperation>())
            : database.RoutingOperations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.RevisionId))
                .OrderBy(x => x.Sequence)
                .ToListAsync(cancellationToken);

    internal static ProductionDefinitionView View(
        ProductionDefinition definition,
        IReadOnlyList<ProductionDefinitionRevisionView> revisions) => new(
        definition.Id,
        definition.Version,
        definition.Code,
        definition.Name,
        definition.ItemId,
        definition.LegalEntityId,
        definition.FacilityId,
        definition.ProductionModel,
        definition.Status,
        definition.ActiveRevisionId,
        definition.CreatedAt,
        definition.UpdatedAt,
        revisions);

    internal static ProductionDefinitionRevisionView RevisionView(
        ProductionDefinitionRevision revision,
        IEnumerable<BomLine> lines,
        IEnumerable<RoutingOperation> operations) => new(
        revision.Id,
        revision.DefinitionId,
        revision.RevisionCode,
        revision.Status,
        revision.EffectiveFrom,
        revision.EffectiveTo,
        revision.Version,
        revision.ActivatedAt,
        revision.LockedAt,
        revision.CreatedAt,
        revision.UpdatedAt,
        lines.OrderBy(x => x.LineNumber).Select(LineView).ToList(),
        operations.OrderBy(x => x.Sequence).Select(OperationView).ToList());

    internal static BomLineView LineView(BomLine line) => new(
        line.Id,
        line.LineNumber,
        line.LineType,
        line.ItemId,
        Format.Quantity(line.QuantityPerParent, line.Uom),
        line.Uom,
        line.ScrapFactor.ToString("0.0000", CultureInfo.InvariantCulture),
        line.IssuePolicy,
        line.PlannedYieldPercentage?.ToString("0.0000", CultureInfo.InvariantCulture),
        line.OutputType,
        string.Equals(line.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal)
            ? ProductionAllocations.Format(ProductionAllocations.Effective(line.AllocationPercentage, line.OutputType))
            : null);

    internal static RoutingOperationView OperationView(RoutingOperation operation) => new(
        operation.Id,
        operation.Sequence,
        operation.WorkCenterId,
        operation.SetupMinutes,
        operation.RunTimeMinutesPerUnit.ToString("0.0000", CultureInfo.InvariantCulture),
        operation.Instructions);

    internal static async Task<ProductionDefinitionView> ViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        bool includeRevisions,
        CancellationToken cancellationToken)
    {
        var definition = await FindAsync(database, tenantId, definitionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production definition matches the identifier.");

        if (!includeRevisions)
        {
            return View(definition, []);
        }

        var revisions = await RevisionsAsync(database, tenantId, definitionId, cancellationToken);
        var revisionIds = revisions.Select(x => x.Id).ToList();
        var lines = await LinesAsync(database, tenantId, revisionIds, cancellationToken);
        var operations = await OperationsAsync(database, tenantId, revisionIds, cancellationToken);

        var linesByRevision = lines
            .GroupBy(x => x.RevisionId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var operationsByRevision = operations
            .GroupBy(x => x.RevisionId)
            .ToDictionary(x => x.Key, x => x.ToList());

        return View(
            definition,
            revisions
                .Select(revision => RevisionView(
                    revision,
                    linesByRevision.GetValueOrDefault(revision.Id, []),
                    operationsByRevision.GetValueOrDefault(revision.Id, [])))
                .ToList());
    }
}
