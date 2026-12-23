using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionDefinitionsEndpoints
{
    internal static async Task<IResult> Deactivate(
        Guid productionDefinitionId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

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

        request.RequireVersion(definition.Version);

        if (string.Equals(definition.Status, DefinitionStatuses.Inactive, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(definition.Version);
            return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
                database,
                tenantId,
                definition.Id,
                true,
                cancellationToken));
        }

        var revisionIds = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DefinitionId == definition.Id)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        var inUse = await database.ProductionOrders
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && (x.Status == ProductionOrderStatuses.Released || x.Status == ProductionOrderStatuses.InProgress)
                    && (x.DefinitionId == definition.Id
                        || revisionIds.Contains(x.DefinitionRevisionId)
                        || (x.RoutingRevisionId != null && revisionIds.Contains(x.RoutingRevisionId.Value))),
                cancellationToken);

        if (inUse)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_IN_USE,
                "The definition is referenced by released or in-progress production orders.",
                new Dictionary<string, string> { ["productionDefinitionId"] = definition.Id.ToString() });
        }

        var updated = definition with
        {
            Status = DefinitionStatuses.Inactive,
            Version = definition.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(definition).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionDeactivated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    definition.Code,
                    definition.ItemId,
                    definition.LegalEntityId,
                    previousStatus = definition.Status,
                    status = updated.Status,
                    version = updated.Version,
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "deactivated",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                new { status = definition.Status, definition.Version },
                new { status = updated.Status, updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
            database,
            tenantId,
            definition.Id,
            true,
            cancellationToken));
    }

    internal static async Task<IResult> Reactivate(
        Guid productionDefinitionId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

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

        request.RequireVersion(definition.Version);

        if (string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(definition.Version);
            return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
                database,
                tenantId,
                definition.Id,
                true,
                cancellationToken));
        }

        var updated = definition with
        {
            Status = DefinitionStatuses.Active,
            Version = definition.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(definition).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionReactivated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    definition.Code,
                    definition.ItemId,
                    definition.LegalEntityId,
                    previousStatus = definition.Status,
                    status = updated.Status,
                    version = updated.Version,
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "reactivated",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                new { status = definition.Status, definition.Version },
                new { status = updated.Status, updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
            database,
            tenantId,
            definition.Id,
            true,
            cancellationToken));
    }
}
