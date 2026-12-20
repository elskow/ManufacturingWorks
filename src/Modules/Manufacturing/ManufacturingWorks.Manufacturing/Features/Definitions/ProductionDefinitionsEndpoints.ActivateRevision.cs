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
    internal static async Task<IResult> ActivateRevision(
        Guid productionDefinitionId,
        ActivateProductionRevisionRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.RevisionId is not { } revisionId || revisionId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A revision is required.",
                new Dictionary<string, string> { ["revisionId"] = "Required." });
        }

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

        var revision = await ProductionDefinitionQueries.LockRevisionAsync(
            database,
            tenantId,
            productionDefinitionId,
            revisionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production definition revision matches the identifier.");

        if (string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_ALREADY_ACTIVE,
                "The revision is already the active revision of the definition.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        var activeRevisions = await database.ProductionDefinitionRevisions
            .Where(x => x.TenantId == tenantId
                && x.DefinitionId == definition.Id
                && x.Status == RevisionStatuses.Active)
            .ToListAsync(cancellationToken);

        foreach (var active in activeRevisions)
        {
            database.Entry(active).CurrentValues.SetValues(active with
            {
                Status = RevisionStatuses.Inactive,
                Version = active.Version + 1,
                UpdatedAt = now,
            });
        }

        await database.SaveChangesAsync(cancellationToken);

        var activated = revision with
        {
            Status = RevisionStatuses.Active,
            ActivatedAt = revision.ActivatedAt ?? now,
            Version = revision.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(revision).CurrentValues.SetValues(activated);

        var updatedDefinition = definition with
        {
            Version = definition.Version + 1,
            ActiveRevisionId = revision.Id,
            UpdatedAt = now,
        };

        database.Entry(definition).CurrentValues.SetValues(updatedDefinition);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionRevisionActivated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    revisionId = revision.Id,
                    revisionCode = revision.RevisionCode,
                    previousRevisionId = definition.ActiveRevisionId,
                    definitionVersion = updatedDefinition.Version,
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_CONFLICT,
                "Another revision became active for this definition.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "revision_activated",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                new { activeRevisionId = definition.ActiveRevisionId },
                new { activeRevisionId = revision.Id, definitionVersion = updatedDefinition.Version }),
            cancellationToken);

        context.SetVersionHeader(updatedDefinition.Version);
        return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
            database,
            tenantId,
            definition.Id,
            true,
            cancellationToken));
    }
}
