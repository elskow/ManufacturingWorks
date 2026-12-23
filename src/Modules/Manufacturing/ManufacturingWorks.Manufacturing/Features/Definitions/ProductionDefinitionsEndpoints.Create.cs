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

internal static partial class ProductionDefinitionsEndpoints
{
    internal static async Task<IResult> Create(
        CreateProductionDefinitionRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IFacilityDirectory facilities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var productionModel = NormalizeProductionModel(body.ProductionModel);
        var permission = ManufacturingPermissions.DefinitionPermissionFor(productionModel);

        if (body.LegalEntityId is { } scopedLegalEntityId && scopedLegalEntityId != Guid.Empty)
        {
            await scopeAuthorizer.Demand(permission, scopedLegalEntityId, cancellationToken);
        }
        else
        {
            session.Demand(permission);
        }

        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.ItemId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An item is required.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, body.ItemId, cancellationToken);

        if (!ManufacturingItems.IsProductionItem(item))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                "Production definitions apply only to semi-finished and finished-good items.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        if (body.LegalEntityId is { } legalEntityId)
        {
            var entity = await legalEntities.Get(legalEntityId, cancellationToken);
            ManufacturingFormat.EnsureActive(entity);
        }

        if (body.FacilityId is { } facilityId)
        {
            var facility = await facilities.Find(facilityId, cancellationToken);

            if (facility is null
                || !facility.IsActive
                || (body.LegalEntityId is { } scopedEntity && facility.LegalEntityId != scopedEntity))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The facility must be active and belong to the definition's legal entity.",
                    new Dictionary<string, string> { ["facilityId"] = "An active facility of the legal entity." });
            }
        }

        var code = Format.Text(body.Code, "code", 32, true).ToUpperInvariant();
        var name = Format.Text(body.Name, "name", 128, false);

        if (name.Length == 0)
        {
            name = $"{item.Code} {productionModel}";
        }

        var scopes = await database.ProductionDefinitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ItemId == body.ItemId
                && x.ProductionModel == productionModel)
            .Select(x => new { x.LegalEntityId, x.FacilityId })
            .ToListAsync(cancellationToken);

        if (scopes.Any(x => x.LegalEntityId == body.LegalEntityId && x.FacilityId == body.FacilityId))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_DUPLICATE,
                "A production definition already covers this item, facility, and model scope.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        var codeExists = await database.ProductionDefinitions
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken);

        if (codeExists)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_CODE_DUPLICATE,
                $"Definition code {code} is already in use.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var definition = new ProductionDefinition
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            ItemId = body.ItemId,
            LegalEntityId = body.LegalEntityId,
            FacilityId = body.FacilityId,
            ProductionModel = productionModel,
            Status = DefinitionStatuses.Active,
            ActiveRevisionId = null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ProductionDefinitions.Add(definition);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    definition.Code,
                    definition.ItemId,
                    definition.LegalEntityId,
                    definition.ProductionModel,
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
            if (string.Equals(
                    DatabaseErrors.UniqueViolationConstraint(exception),
                    "ux_production_definitions_scope",
                    StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_DEFINITION_DUPLICATE,
                    "A production definition already covers this item, facility, and model scope.",
                    new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
            }

            throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_CODE_DUPLICATE,
                "A production definition with this code already exists.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry("created", "ProductionDefinition", definition.Id, definition.LegalEntityId ?? Guid.Empty, null, new
            {
                definition.Code,
                definition.ItemId,
                definition.ProductionModel,
            }),
            cancellationToken);

        context.SetVersionHeader(definition.Version);
        return Results.Created(
            $"/api/v1/production-definitions/{definition.Id}",
            ProductionDefinitionQueries.View(definition, []));
    }
}
