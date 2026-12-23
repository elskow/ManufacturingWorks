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

internal static class ProductionOrdersEndpoints
{
    internal static async Task<IResult> Create(
        CreateProductionOrderRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IFacilityDirectory facilities,
        IDepartmentDirectory departments,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.FacilityId == Guid.Empty || body.OutputItemId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity, a facility, and an output item are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["facilityId"] = "Required.",
                    ["outputItemId"] = "Required.",
                });
        }

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderCreate, body.LegalEntityId, cancellationToken);

        if (body.DefinitionRevisionIds is not { } revisionIds)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "A production order names its definition revisions explicitly.",
                new Dictionary<string, string> { ["definitionRevisionIds"] = "Required." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var facility = await facilities.Find(body.FacilityId, cancellationToken);

        if (facility is null || facility.LegalEntityId != body.LegalEntityId || !facility.IsActive)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The facility must be active and belong to the legal entity.",
                new Dictionary<string, string> { ["facilityId"] = "An active facility of the legal entity." });
        }

        if (body.DepartmentId is { } departmentId
            && !await departments.EnsureActiveAsync(tenantId, departmentId, [body.LegalEntityId], cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_DEPARTMENT_INVALID,
                "The department is unknown, inactive, or belongs to another legal entity.",
                new Dictionary<string, string> { ["departmentId"] = "An active department of the legal entity is required." });
        }

        var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, body.OutputItemId, cancellationToken);
        var productionModel = ProductionDefinitionsEndpoints.NormalizeProductionModel(body.ProductionModel);

        var planned = ManufacturingFormat.ParseQuantity(body.PlannedQuantity, "plannedQuantity");
        var plannedQuantity = await ManufacturingItems.BaseQuantityAsync(
            uomConverter,
            tenantId,
            item,
            planned.Value,
            planned.Uom,
            cancellationToken);

        if (plannedQuantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_PLANNED_QUANTITY_INVALID,
                "The planned quantity must be greater than zero.",
                new Dictionary<string, string> { ["plannedQuantity"] = "Greater than zero." });
        }

        var plannedStart = Format.EnsureDate(body.PlannedStart, "plannedStart");
        var plannedFinish = Format.EnsureDate(body.PlannedFinish, "plannedFinish");

        if (plannedStart > plannedFinish)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                "Planned start is later than planned finish.",
                new Dictionary<string, string> { ["dates"] = "plannedStart is on or before plannedFinish." });
        }

        ProductionDefinitionRevision revision;
        ProductionDefinitionRevision? routingRevision = null;
        ProductionDefinition definition;
        Guid? routingRevisionId;

        if (string.Equals(productionModel, ProductionModels.Process, StringComparison.Ordinal))
        {
            if (revisionIds.FormulaRevisionId is not { } formulaRevisionId || formulaRevisionId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "A process production order requires a formula revision.",
                    new Dictionary<string, string> { ["definitionRevisionIds.formulaRevisionId"] = "Required." });
            }

            if (revisionIds.BomRevisionId is not null || revisionIds.RoutingRevisionId is not null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A process production order names only a formula revision.",
                    new Dictionary<string, string> { ["definitionRevisionIds"] = "formulaRevisionId only." });
            }

            revision = await database.ProductionDefinitionRevisions
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == formulaRevisionId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The selected formula revision does not exist.",
                    new Dictionary<string, string> { ["definitionRevisionIds.formulaRevisionId"] = formulaRevisionId.ToString() });
            definition = await database.ProductionDefinitions
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == revision.DefinitionId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The selected formula revision belongs to no production definition.",
                    new Dictionary<string, string> { ["definitionRevisionIds.formulaRevisionId"] = formulaRevisionId.ToString() });
            routingRevisionId = null;
        }
        else
        {
            if (revisionIds.FormulaRevisionId is not null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A discrete production order names BOM and routing revisions, not a formula revision.",
                    new Dictionary<string, string> { ["definitionRevisionIds"] = "bomRevisionId and routingRevisionId." });
            }

            if (revisionIds.BomRevisionId is not { } bomRevisionId
                || bomRevisionId == Guid.Empty
                || revisionIds.RoutingRevisionId is not { } requestedRoutingRevisionId
                || requestedRoutingRevisionId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "A discrete production order requires BOM and routing revisions.",
                    new Dictionary<string, string>
                    {
                        ["definitionRevisionIds.bomRevisionId"] = "Required.",
                        ["definitionRevisionIds.routingRevisionId"] = "Required.",
                    });
            }

            revision = await database.ProductionDefinitionRevisions
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == bomRevisionId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The selected BOM revision does not exist.",
                    new Dictionary<string, string> { ["definitionRevisionIds.bomRevisionId"] = bomRevisionId.ToString() });
            routingRevision = requestedRoutingRevisionId == bomRevisionId
                ? revision
                : await database.ProductionDefinitionRevisions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == requestedRoutingRevisionId,
                        cancellationToken)
                    ?? throw new Rejection(
                        RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                        "The selected routing revision does not exist.",
                        new Dictionary<string, string> { ["definitionRevisionIds.routingRevisionId"] = requestedRoutingRevisionId.ToString() });

            if (routingRevision.DefinitionId != revision.DefinitionId)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The BOM and routing revisions must belong to the same production definition.",
                    new Dictionary<string, string> { ["definitionRevisionIds"] = "Same definition." });
            }

            definition = await database.ProductionDefinitions
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == revision.DefinitionId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The selected BOM revision belongs to no production definition.",
                    new Dictionary<string, string> { ["definitionRevisionIds.bomRevisionId"] = bomRevisionId.ToString() });

            var bomActive = string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal);
            var routingActive = string.Equals(routingRevision.Status, RevisionStatuses.Active, StringComparison.Ordinal);

            if (!bomActive || !routingActive)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The selected BOM and routing revisions must be active.",
                    new Dictionary<string, string> { ["definitionRevisionIds"] = "Active revisions." });
            }

            routingRevisionId = routingRevision.Id;
        }

        var revisionActive = string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal);
        var definitionActive = string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal);
        var modelMatches = string.Equals(definition.ProductionModel, productionModel, StringComparison.Ordinal);
        var itemMatches = definition.ItemId == body.OutputItemId;
        var scopeMatches = definition.LegalEntityId is null || definition.LegalEntityId == body.LegalEntityId;

        if (!revisionActive || !definitionActive || !modelMatches || !itemMatches || !scopeMatches)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The selected revisions are not active revisions of the item and scope.",
                new Dictionary<string, string> { ["definitionRevisionIds"] = "Active revisions of the item and scope." });
        }

        var effectiveFields = new Dictionary<string, string>(StringComparer.Ordinal);
        RevisionEffectivity.AddFailure(
            effectiveFields,
            string.Equals(productionModel, ProductionModels.Process, StringComparison.Ordinal)
                ? "definitionRevisionIds.formulaRevisionId"
                : "definitionRevisionIds.bomRevisionId",
            revision,
            plannedStart);

        if (routingRevision is not null)
        {
            RevisionEffectivity.AddFailure(
                effectiveFields,
                "definitionRevisionIds.routingRevisionId",
                routingRevision,
                plannedStart);
        }

        if (effectiveFields.Count > 0)
        {
            throw new Rejection(
                ManufacturingRejectionCodes.RevisionNotEffective,
                "The selected definition revisions are not effective on the planned start date.",
                effectiveFields);
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Manufacturing", "production_order", body.LegalEntityId),
            cancellationToken);

        var order = new ProductionOrder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            OrderNumber = allocated.Value,
            LegalEntityId = body.LegalEntityId,
            FacilityId = body.FacilityId,
            DepartmentId = body.DepartmentId,
            OutputItemId = body.OutputItemId,
            PlannedQuantity = plannedQuantity,
            Uom = item.BaseUom,
            ProductionModel = productionModel,
            DefinitionId = definition.Id,
            DefinitionRevisionId = revision.Id,
            RoutingRevisionId = routingRevisionId,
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
            MaterialPlanId = null,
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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ProductionOrders.Add(order);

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
                    definitionRevisionIds = PlannedOrderQueries.DefinitionRevisionIds(
                        productionModel,
                        revision.Id,
                        routingRevisionId),
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry("created", "ProductionOrder", order.Id, order.LegalEntityId, null, new
            {
                order.OrderNumber,
                order.OutputItemId,
                order.PlannedQuantity,
                order.Uom,
                order.ProductionModel,
                order.DefinitionRevisionId,
                definitionRevisionIds = PlannedOrderQueries.DefinitionRevisionIds(
                    productionModel,
                    revision.Id,
                    routingRevisionId),
            }),
            cancellationToken);

        var outputLines = await ProductionOrderQueries.OutputLinesAsync(
            database,
            tenantId,
            order.DefinitionRevisionId,
            cancellationToken);
        context.SetVersionHeader(order.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionOrderQueries.View(order, [], [], outputLines));
    }

    internal static async Task<IResult> List(
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        string? status,
        Guid? legalEntityId,
        Guid? facilityId,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var explicitEntity = legalEntityId is { } scopeEntityId && scopeEntityId != Guid.Empty;
        if (explicitEntity)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.Read, legalEntityId!.Value, cancellationToken);
        }
        else
        {
            session.Demand(ManufacturingPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (explicitEntity)
        {
            query = query.Where(x => x.LegalEntityId == legalEntityId!.Value);
        }
        else
        {
            var candidates = await query.Select(x => x.LegalEntityId).Distinct().ToListAsync(cancellationToken);
            var allowedEntities = await scopeAuthorizer.AllowedLegalEntityIds(
                ManufacturingPermissions.Read,
                candidates,
                cancellationToken);
            query = query.Where(x => allowedEntities.Contains(x.LegalEntityId));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        if (facilityId is { } facility)
        {
            query = query.Where(x => x.FacilityId == facility);
        }

        if (itemId is { } item)
        {
            query = query.Where(x => x.OutputItemId == item);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var orderIds = rows.Select(x => x.Id).ToList();

        var materials = orderIds.Count == 0
            ? []
            : await database.ProductionOrderMaterials
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && orderIds.Contains(x.ProductionOrderId))
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);

        var operations = orderIds.Count == 0
            ? []
            : await database.ProductionOrderOperations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && orderIds.Contains(x.ProductionOrderId))
                .OrderBy(x => x.Sequence)
                .ToListAsync(cancellationToken);

        var unsnapshottedRevisionIds = rows
            .Where(x => x.DefinitionSnapshot is null)
            .Select(x => x.DefinitionRevisionId)
            .Distinct()
            .ToList();
        var outputLines = unsnapshottedRevisionIds.Count == 0
            ? []
            : await database.BomLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && unsnapshottedRevisionIds.Contains(x.RevisionId)
                    && x.LineType == DefinitionLineTypes.Output)
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);

        var materialsByOrder = materials
            .GroupBy(x => x.ProductionOrderId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var operationsByOrder = operations
            .GroupBy(x => x.ProductionOrderId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var outputLinesByRevision = outputLines
            .GroupBy(x => x.RevisionId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var closedOrders = rows
            .Where(x => string.Equals(x.Status, ProductionOrderStatuses.Closed, StringComparison.Ordinal))
            .ToList();
        var outputCostsByOrder = await ProductionOrderQueries.OutputCostsAsync(
            database,
            tenantId,
            closedOrders,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ProductionOrderView>(
            rows.Select(order => ProductionOrderQueries.View(
                order,
                materialsByOrder.GetValueOrDefault(order.Id, []),
                operationsByOrder.GetValueOrDefault(order.Id, []),
                order.DefinitionSnapshot is null
                    ? outputLinesByRevision.GetValueOrDefault(order.DefinitionRevisionId, [])
                    : null,
                outputCostsByOrder.GetValueOrDefault(order.Id, [])))
                .ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var order = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, order.LegalEntityId, cancellationToken);

        if (legalEntityId is { } requestedEntity
            && requestedEntity != Guid.Empty
            && requestedEntity != order.LegalEntityId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the legal entity.");
        }

        var materials = await ProductionOrderQueries.MaterialsAsync(database, tenantId, productionOrderId, cancellationToken);
        var operations = await ProductionOrderQueries.OperationsAsync(database, tenantId, productionOrderId, cancellationToken);
        var outputLines = order.DefinitionSnapshot is null
            ? await ProductionOrderQueries.OutputLinesAsync(database, tenantId, order.DefinitionRevisionId, cancellationToken)
            : null;
        var outputCosts = order.Status == ProductionOrderStatuses.Closed
            ? (await ProductionOrderQueries.OutputCostsAsync(database, tenantId, [order], cancellationToken))
                .GetValueOrDefault(order.Id, [])
            : [];

        context.SetVersionHeader(order.Version);
        return Results.Ok(ProductionOrderQueries.View(order, materials, operations, outputLines, outputCosts));
    }
}
