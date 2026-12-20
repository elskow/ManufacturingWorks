using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionDefinitionsEndpoints
{
    internal static async Task<IResult> UpdateRevision(
        Guid productionDefinitionId,
        Guid revisionId,
        CreateProductionDefinitionRevisionRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var definition = await ProductionDefinitionQueries.LockAsync(
            database,
            tenantId,
            productionDefinitionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production definition matches the identifier.");

        if (definition.LegalEntityId is { } legalEntityId)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.DefinitionPermissionFor(definition.ProductionModel), legalEntityId, cancellationToken);
        }
        else
        {
            session.Demand(ManufacturingPermissions.DefinitionPermissionFor(definition.ProductionModel));
        }

        var revision = await ProductionDefinitionQueries.LockRevisionAsync(
            database,
            tenantId,
            productionDefinitionId,
            revisionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production definition revision matches the identifier.");

        request.RequireVersion(revision.Version);

        var pinned = revision.LockedAt is not null
            || await database.ProductionOrders
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && (x.DefinitionRevisionId == revision.Id || x.RoutingRevisionId == revision.Id)
                        && x.Status != ProductionOrderStatuses.Draft
                        && x.Status != ProductionOrderStatuses.Planned
                        && x.Status != ProductionOrderStatuses.Cancelled,
                    cancellationToken);

        if (pinned || !string.Equals(revision.Status, RevisionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_IMMUTABLE,
                "A pinned or non-draft revision cannot be changed.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        var prepared = await ProductionRevisionBuilder.PrepareAsync(
            database,
            items,
            uomConverter,
            tenantId,
            definition,
            body,
            revision.Id,
            cancellationToken);

        var lines = prepared.Lines
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();
        var operations = prepared.Operations
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.BomLines
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ExecuteDeleteAsync(cancellationToken);
        await database.RoutingOperations
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ExecuteDeleteAsync(cancellationToken);

        var updated = revision with
        {
            RevisionCode = prepared.RevisionCode,
            EffectiveFrom = prepared.EffectiveFrom,
            EffectiveTo = prepared.EffectiveTo,
            Version = revision.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(revision).CurrentValues.SetValues(updated);
        database.BomLines.AddRange(lines);
        database.RoutingOperations.AddRange(operations);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionRevisionUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    revisionId = revision.Id,
                    revisionCode = updated.RevisionCode,
                    version = updated.Version,
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "revision_updated",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                new { revisionId = revision.Id, version = revision.Version },
                new { revisionId = revision.Id, version = updated.Version, revisionCode = updated.RevisionCode }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(ProductionDefinitionQueries.RevisionView(updated, lines, operations));
    }
}
