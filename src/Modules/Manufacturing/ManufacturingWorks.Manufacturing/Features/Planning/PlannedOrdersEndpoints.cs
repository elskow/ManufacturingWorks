using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static class PlannedOrdersEndpoints
{
    internal static async Task<IResult> Confirm(
        Guid materialPlanId,
        Guid plannedOrderId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IFacilityDirectory facilities,
        IDocumentNumbering numbering,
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

        var plan = await database.MaterialPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == materialPlanId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material plan matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.PlanningRun, plan.LegalEntityId, cancellationToken);


        var planned = await PlannedOrderQueries.LockAsync(
            database,
            tenantId,
            materialPlanId,
            plannedOrderId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No planned order matches the identifier.");

        if (string.Equals(planned.Status, PlannedOrderStatuses.Confirmed, StringComparison.Ordinal))
        {
            context.SetVersionHeader(planned.Version);
            return Results.Ok(PlannedOrderQueries.View(planned));
        }

        if (!string.Equals(planned.Status, PlannedOrderStatuses.Planned, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_PLANNED_ORDER_STATE_INVALID,
                $"A planned order in {planned.Status} cannot be confirmed.",
                new Dictionary<string, string> { ["status"] = planned.Status });
        }

        if (!string.Equals(planned.Action, MaterialPlanActions.Produce, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_PLANNED_ORDER_ACTION_INVALID,
                "Only a produce planned order can be confirmed into a production order.",
                new Dictionary<string, string> { ["action"] = planned.Action });
        }

        request.RequireVersion(planned.Version);

        if (planned.DefinitionId is not { } definitionId
            || planned.DefinitionRevisionId is not { } revisionId
            || planned.FacilityId is not { } facilityId)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The planned order does not carry a complete production definition and facility.");
        }

        var entity = await legalEntities.Get(plan.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var facility = await facilities.Find(facilityId, cancellationToken);

        if (facility is null || facility.LegalEntityId != plan.LegalEntityId || !facility.IsActive)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The facility must be active and belong to the order's legal entity.",
                new Dictionary<string, string> { ["facilityId"] = "An active facility of the legal entity." });
        }

        var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, planned.ItemId, cancellationToken);

        if (!ManufacturingItems.IsProductionItem(item))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                "Production orders apply only to semi-finished and finished-good items.",
                new Dictionary<string, string> { ["itemId"] = planned.ItemId.ToString() });
        }

        var revision = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.DefinitionId == definitionId
                    && x.Id == revisionId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The planned order's definition revision does not exist.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });

        var definition = await database.ProductionDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == definitionId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The planned order's definition does not exist.",
                new Dictionary<string, string> { ["definitionId"] = definitionId.ToString() });

        if (!string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal)
            || !string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal)
            || definition.ItemId != planned.ItemId
            || (definition.LegalEntityId is { } scoped && scoped != plan.LegalEntityId)
            || !string.Equals(definition.ProductionModel, planned.ProductionModel, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The planned order's definition revision is not active for the item and scope.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });
        }

        var plannedStart = planned.PlannedStart ?? planned.NeedDate;
        var plannedFinish = planned.PlannedFinish ?? planned.NeedDate;

        if (plannedStart > plannedFinish)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                "Planned start is later than planned finish.",
                new Dictionary<string, string> { ["dates"] = "plannedStart is on or before plannedFinish." });
        }

        var effectiveFields = new Dictionary<string, string>(StringComparer.Ordinal);
        RevisionEffectivity.AddFailure(effectiveFields, "definitionRevisionId", revision, plannedStart);

        if (effectiveFields.Count > 0)
        {
            throw new Rejection(
                ManufacturingRejectionCodes.RevisionNotEffective,
                "The selected definition revision is not effective on the planned start date.",
                effectiveFields);
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Manufacturing", "production_order", plan.LegalEntityId),
            cancellationToken);
        var order = new ProductionOrder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            OrderNumber = allocated.Value,
            LegalEntityId = plan.LegalEntityId,
            FacilityId = facilityId,
            OutputItemId = planned.ItemId,
            PlannedQuantity = planned.Quantity,
            Uom = item.BaseUom,
            ProductionModel = definition.ProductionModel,
            DefinitionId = definition.Id,
            DefinitionRevisionId = revision.Id,
            RoutingRevisionId = string.Equals(definition.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal)
                ? revision.Id
                : null,
            RevisionCode = revision.RevisionCode,
            DefinitionSnapshot = null,
            Status = ProductionOrderStatuses.Draft,
            PlannedStart = plannedStart,
            PlannedFinish = plannedFinish,
            OutputQuantity = 0,
            ScrapQuantity = 0,
            LossQuantity = 0,
            Yield = null,
            ParentProductionOrderId = null,
            ParentLotId = null,
            OutputLotId = null,
            CancellationReason = null,
            MaterialPlanId = plan.Id,
            MaterialValue = 0,
            LaborValue = 0,
            MachineValue = 0,
            OverheadValue = 0,
            WipValue = 0,
            VarianceValue = null,
            Currency = entity.BaseCurrency,
            PostingReference = null,
            ReleasedAt = null,
            CompletedAt = null,
            ClosedAt = null,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var updated = planned with
        {
            Status = PlannedOrderStatuses.Confirmed,
            ProductionOrderId = order.Id,
            Version = planned.Version + 1,
            UpdatedAt = now,
        };

        database.ProductionOrders.Add(order);
        database.Entry(planned).CurrentValues.SetValues(updated);

        var planLines = await database.MaterialPlanLines
            .Where(x => x.TenantId == tenantId
                && x.PlanId == materialPlanId
                && x.PlannedOrderId == plannedOrderId)
            .ToListAsync(cancellationToken);

        foreach (var line in planLines)
        {
            database.Entry(line).CurrentValues.SetValues(line with { ProductionOrderId = order.Id });
        }

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    order.OrderNumber,
                    order.LegalEntityId,
                    order.FacilityId,
                    order.OutputItemId,
                    order.PlannedQuantity,
                    order.Uom,
                    order.ProductionModel,
                    definitionId = definition.Id,
                    definitionRevisionId = revision.Id,
                    revisionCode = revision.RevisionCode,
                    definitionRevisionIds = PlannedOrderQueries.ProductionOrderDefinitionRevisionIds(order),
                    materialPlanId = plan.Id,
                    plannedOrderId = planned.Id,
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "confirmed",
                "PlannedOrder",
                planned.Id,
                planned.LegalEntityId,
                new { status = planned.Status, planned.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    productionOrderId = order.Id,
                    order.OrderNumber,
                }),
            cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "created",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                null,
                new
                {
                    order.OrderNumber,
                    order.OutputItemId,
                    order.PlannedQuantity,
                    order.Uom,
                    order.ProductionModel,
                    order.DefinitionRevisionId,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(PlannedOrderQueries.View(updated));
    }

    internal static async Task<IResult> Ignore(
        Guid materialPlanId,
        Guid plannedOrderId,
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

        var plan = await database.MaterialPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == materialPlanId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material plan matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.PlanningRun, plan.LegalEntityId, cancellationToken);


        var planned = await PlannedOrderQueries.LockAsync(
            database,
            tenantId,
            materialPlanId,
            plannedOrderId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No planned order matches the identifier.");

        if (string.Equals(planned.Status, PlannedOrderStatuses.Ignored, StringComparison.Ordinal))
        {
            context.SetVersionHeader(planned.Version);
            return Results.Ok(PlannedOrderQueries.View(planned));
        }

        if (!string.Equals(planned.Status, PlannedOrderStatuses.Planned, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_PLANNED_ORDER_STATE_INVALID,
                $"A planned order in {planned.Status} cannot be ignored.",
                new Dictionary<string, string> { ["status"] = planned.Status });
        }

        request.RequireVersion(planned.Version);

        var updated = planned with
        {
            Status = PlannedOrderStatuses.Ignored,
            Version = planned.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(planned).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "ignored",
                "PlannedOrder",
                planned.Id,
                planned.LegalEntityId,
                new { status = planned.Status, planned.Version },
                new { status = updated.Status, updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(PlannedOrderQueries.View(updated));
    }
}
