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
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IFacilityDirectory facilities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.OrderManage);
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

        if (body.DefinitionRevisionId is not { } revisionId || revisionId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "A production order names its definition revision explicitly.",
                new Dictionary<string, string> { ["definitionRevisionId"] = "Required." });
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

        var item = await ManufacturingItems.EnsureItemAsync(items, body.OutputItemId, cancellationToken);
        var productionModel = ProductionDefinitionsEndpoints.NormalizeProductionModel(body.ProductionModel);

        var planned = ManufacturingFormat.ParseQuantity(body.PlannedQuantity, "plannedQuantity");
        var plannedQuantity = await ManufacturingItems.BaseQuantityAsync(
            uomConverter,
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

        var revision = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == revisionId, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The selected definition revision does not exist.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });

        var definition = await database.ProductionDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == revision.DefinitionId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The selected revision belongs to no production definition.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });

        var revisionActive = string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal);
        var definitionActive = string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal);
        var modelMatches = string.Equals(definition.ProductionModel, productionModel, StringComparison.Ordinal);
        var itemMatches = definition.ItemId == body.OutputItemId;
        var scopeMatches = definition.LegalEntityId is null || definition.LegalEntityId == body.LegalEntityId;

        if (!revisionActive || !definitionActive || !modelMatches || !itemMatches || !scopeMatches)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The selected revision is not an active revision of the item and scope.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });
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
            OutputItemId = body.OutputItemId,
            PlannedQuantity = plannedQuantity,
            Uom = item.BaseUom,
            ProductionModel = productionModel,
            DefinitionId = definition.Id,
            DefinitionRevisionId = revision.Id,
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
            }),
            cancellationToken);

        context.SetVersionHeader(order.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionOrderQueries.View(order, [], []));
    }

    internal static async Task<IResult> List(
        ManufacturingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        string? status,
        Guid? legalEntityId,
        Guid? facilityId,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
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

        var materialsByOrder = materials
            .GroupBy(x => x.ProductionOrderId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var operationsByOrder = operations
            .GroupBy(x => x.ProductionOrderId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ProductionOrderView>(
            rows.Select(order => ProductionOrderQueries.View(
                order,
                materialsByOrder.GetValueOrDefault(order.Id, []),
                operationsByOrder.GetValueOrDefault(order.Id, [])))
                .ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid productionOrderId,
        ManufacturingDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var order = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        var materials = await ProductionOrderQueries.MaterialsAsync(database, tenantId, productionOrderId, cancellationToken);
        var operations = await ProductionOrderQueries.OperationsAsync(database, tenantId, productionOrderId, cancellationToken);

        context.SetVersionHeader(order.Version);
        return Results.Ok(ProductionOrderQueries.View(order, materials, operations));
    }
}
