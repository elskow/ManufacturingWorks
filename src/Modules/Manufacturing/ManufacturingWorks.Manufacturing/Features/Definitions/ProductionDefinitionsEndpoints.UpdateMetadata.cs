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
    internal static async Task<IResult> UpdateMetadata(
        Guid productionDefinitionId,
        UpdateProductionDefinitionRequest body,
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

        if (body is null || (body.Code is null && body.Name is null))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Provide a code or a name to update.",
                new Dictionary<string, string> { ["name"] = "Code or name is required." });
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

        request.RequireVersion(definition.Version);

        var code = body.Code is null
            ? definition.Code
            : Format.Text(body.Code, "code", 32, true).ToUpperInvariant();
        var name = body.Name is null
            ? definition.Name
            : Format.Text(body.Name, "name", 128, true);

        if (code != definition.Code)
        {
            var duplicate = await database.ProductionDefinitions
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId && x.Id != definition.Id && x.Code == code,
                    cancellationToken);

            if (duplicate)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_DEFINITION_CODE_DUPLICATE,
                    $"Definition code {code} is already in use.",
                    new Dictionary<string, string> { ["code"] = code });
            }
        }

        if (code == definition.Code && name == definition.Name)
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
            Code = code,
            Name = name,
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
                "ProductionDefinitionUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    updated.Code,
                    updated.Name,
                    previousCode = definition.Code,
                    previousName = definition.Name,
                    version = updated.Version,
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
                RejectionCodes.MANUFACTURING_DEFINITION_CODE_DUPLICATE,
                $"Definition code {code} is already in use.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                new { definition.Code, definition.Name, definition.Version },
                new
                {
                    updated.Code,
                    updated.Name,
                    updated.Version,
                    previousCode = definition.Code,
                    previousName = definition.Name,
                }),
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
