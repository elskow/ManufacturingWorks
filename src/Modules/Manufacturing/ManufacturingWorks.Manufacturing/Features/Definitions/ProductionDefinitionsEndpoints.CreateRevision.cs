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
    internal static async Task<IResult> CreateRevision(
        Guid productionDefinitionId,
        CreateProductionDefinitionRevisionRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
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

        var prepared = await ProductionRevisionBuilder.PrepareAsync(
            database,
            items,
            uomConverter,
            tenantId,
            definition,
            body,
            null,
            cancellationToken);

        var revision = new ProductionDefinitionRevision
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            DefinitionId = definition.Id,
            RevisionCode = prepared.RevisionCode,
            Status = RevisionStatuses.Draft,
            EffectiveFrom = prepared.EffectiveFrom,
            EffectiveTo = prepared.EffectiveTo,
            Version = 1,
            ActivatedAt = null,
            LockedAt = null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var lines = prepared.Lines
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();
        var operations = prepared.Operations
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ProductionDefinitionRevisions.Add(revision);
        database.BomLines.AddRange(lines);
        database.RoutingOperations.AddRange(operations);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionRevisionCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    revisionId = revision.Id,
                    revision.RevisionCode,
                    lineCount = lines.Count,
                    operationCount = operations.Count,
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "revision_created",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                null,
                new { revisionId = revision.Id, revision.RevisionCode, lineCount = lines.Count }),
            cancellationToken);

        context.SetVersionHeader(revision.Version);
        return Results.Created(
            $"/api/v1/production-definitions/{definition.Id}",
            ProductionDefinitionQueries.RevisionView(revision, lines, operations));
    }
}
