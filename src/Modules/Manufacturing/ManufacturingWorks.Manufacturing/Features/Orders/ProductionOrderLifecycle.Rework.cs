using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionOrderLifecycle
{
    internal static async Task<IResult> Rework(
        Guid productionOrderId,
        CreateReworkOrderRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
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

        if (body.ParentLotId is not { } parentLotId || parentLotId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REWORK_LOT_INVALID,
                "A rework order requires the parent's output lot.",
                new Dictionary<string, string> { ["parentLotId"] = "Required." });
        }

        if (body.ReworkQuantity is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A rework quantity is required.",
                new Dictionary<string, string> { ["reworkQuantity"] = "Required." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var parent = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderCreate, parent.LegalEntityId, cancellationToken);

        if (parent.Status is not (ProductionOrderStatuses.InProgress or ProductionOrderStatuses.Completed))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {parent.Status} cannot be reworked.",
                new Dictionary<string, string> { ["status"] = parent.Status });
        }

        var parentOutput = await database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ProductionOrderId == parent.Id
                && x.LotId == parentLotId)
            .OrderBy(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (parentOutput is null)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REWORK_LOT_INVALID,
                "The selected lot is not an output lot of the parent order.",
                new Dictionary<string, string> { ["parentLotId"] = parentLotId.ToString() });
        }

        var parentOperations = await ProductionOrderQueries.OperationsAsync(database, tenantId, parent.Id, cancellationToken);
        var parentSequences = parentOperations
            .Select(operation => operation.Sequence)
            .OrderBy(sequence => sequence)
            .ToList();
        int[] selectedSequences;

        if (body.OperationSequences is null)
        {
            selectedSequences = parentSequences.ToArray();
        }
        else
        {
            var requestedSequences = body.OperationSequences
                .Distinct()
                .OrderBy(sequence => sequence)
                .ToList();

            if (requestedSequences.Count == 0
                || requestedSequences.Count != body.OperationSequences.Count
                || requestedSequences.Any(sequence => !parentSequences.Contains(sequence)))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Rework operations must be a non-empty subset of the parent order's operations.",
                    new Dictionary<string, string>
                    {
                        ["operationSequences"] = "A non-empty subset of the parent order's operation sequences.",
                    });
            }

            selectedSequences = requestedSequences.ToArray();
        }

        if (body.OutputLotId is { } outputLotId && outputLotId == parentLotId)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REWORK_LOT_INVALID,
                "A rework order receives a new output lot.",
                new Dictionary<string, string> { ["outputLotId"] = "A new lot." });
        }

        var entity = await legalEntities.Get(parent.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var reworkItemId = parentOutput.ItemId;
        var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, reworkItemId, cancellationToken);

        var requestedQuantity = ManufacturingFormat.ParseQuantity(body.ReworkQuantity, "reworkQuantity");
        var reworkQuantity = await ManufacturingItems.BaseQuantityAsync(
            uomConverter,
            tenantId,
            item,
            requestedQuantity.Value,
            requestedQuantity.Uom,
            cancellationToken);

        var revisionId = body.DefinitionRevisionId ?? parent.DefinitionRevisionId;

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
                cancellationToken);

        if (definition is null
            || !string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal)
            || !string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal)
            || definition.ItemId != reworkItemId
            || (definition.LegalEntityId is { } scoped && scoped != parent.LegalEntityId))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The selected revision is not an active revision of the item and scope.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });
        }

        var plannedStart = Format.EnsureDate(body.PlannedStart ?? parent.PlannedStart, "plannedStart");
        var plannedFinish = Format.EnsureDate(body.PlannedFinish ?? parent.PlannedFinish, "plannedFinish");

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
            new DocumentNumberRequest("Manufacturing", "production_order", parent.LegalEntityId),
            cancellationToken);

        var child = new ProductionOrder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            OrderNumber = allocated.Value,
            LegalEntityId = parent.LegalEntityId,
            FacilityId = parent.FacilityId,
            OutputItemId = reworkItemId,
            PlannedQuantity = reworkQuantity,
            Uom = item.BaseUom,
            ProductionModel = parent.ProductionModel,
            DefinitionId = definition.Id,
            DefinitionRevisionId = revision.Id,
            RoutingRevisionId = string.Equals(parent.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal)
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
            ParentProductionOrderId = parent.Id,
            ParentLotId = parentLotId,
            OutputLotId = body.OutputLotId,
            CancellationReason = null,
            ReworkOperationSequences = selectedSequences,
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

        var parentRequirement = new ProductionOrderMaterial
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProductionOrderId = child.Id,
            LineNumber = 1,
            BomLineId = null,
            ItemId = reworkItemId,
            RequiredQuantity = reworkQuantity,
            IssuedQuantity = 0,
            ConsumedQuantity = 0,
            OverConsumedQuantity = 0,
            Uom = item.BaseUom,
            ScrapFactor = 0,
            IssuePolicy = IssuePolicies.Manual,
            ReservationId = null,
            RequiredDate = child.PlannedStart,
        };

        database.ProductionOrders.Add(child);
        database.ProductionOrderMaterials.Add(parentRequirement);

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
                    productionOrderId = child.Id,
                    child.OrderNumber,
                    child.LegalEntityId,
                    child.FacilityId,
                    child.OutputItemId,
                    child.PlannedQuantity,
                    child.Uom,
                    child.ProductionModel,
                    definitionId = definition.Id,
                    definitionRevisionId = revision.Id,
                    revisionCode = revision.RevisionCode,
                    definitionRevisionIds = PlannedOrderQueries.DefinitionRevisionIds(
                        parent.ProductionModel,
                        revision.Id,
                        string.Equals(parent.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal)
                            ? revision.Id
                            : null),
                    parentProductionOrderId = parent.Id,
                    parentLotId,
                    child.OutputLotId,
                    operationSequences = selectedSequences,
                    materialRequirements = new[]
                    {
                        new
                        {
                            parentRequirement.ItemId,
                            parentRequirement.RequiredQuantity,
                            parentRequirement.Uom,
                            lotId = parentLotId,
                        },
                    },
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry("created", "ProductionOrder", child.Id, child.LegalEntityId, null, new
            {
                child.OrderNumber,
                child.PlannedQuantity,
                parentProductionOrderId = parent.Id,
                parentLotId,
                child.OutputLotId,
                operationSequences = selectedSequences,
                materialLines = 1,
            }),
            cancellationToken);

        var outputLines = await ProductionOrderQueries.OutputLinesAsync(
            database,
            tenantId,
            child.DefinitionRevisionId,
            cancellationToken);
        context.SetVersionHeader(child.Version);
        return Results.Created(
            $"/api/v1/production-orders/{child.Id}",
            ProductionOrderQueries.View(child, [parentRequirement], [], outputLines));

    }

}
