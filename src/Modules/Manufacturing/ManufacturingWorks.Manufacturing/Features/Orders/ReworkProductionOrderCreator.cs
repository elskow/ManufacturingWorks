using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Manufacturing;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

public sealed class ReworkProductionOrderCreator(
    ManufacturingDbContext database,
    IItemCatalog items,
    ILegalEntityDirectory legalEntities,
    IFacilityDirectory facilities,
    IDocumentNumbering numbering,
    IUomConverter uomConverter,
    IAuditTrail auditTrail,
    IHttpContextAccessor httpContextAccessor) : IReworkProductionOrderCreator
{
    private const string Operation = "quality_rework_order";

    public async Task<ReworkProductionOrderResult> CreateAsync(
        CreateReworkProductionOrderRequest request,
        CancellationToken cancellationToken)
    {
        var session = ManufacturingRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var idempotencyKey = (request.IdempotencyKey ?? "").Trim();

        if (idempotencyKey.Length is 0 or > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A rework production order requires an idempotency key of at most 200 characters.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Required, at most 200 characters." });
        }

        var fingerprint = ManufacturingIdempotency.Fingerprint(new
        {
            request.LegalEntityId,
            request.OutputItemId,
            request.Quantity,
            request.Uom,
            request.PlannedStart,
            request.PlannedFinish,
            request.FacilityId,
            request.NonconformanceId,
            request.NonconformanceNumber,
            request.Reason,
        });

        var existingKey = await ManufacturingIdempotency.FindAsync(
            database,
            tenantId,
            Operation,
            idempotencyKey,
            cancellationToken);

        if (existingKey is not null)
        {
            return await ReplayAsync(database, tenantId, existingKey, fingerprint, cancellationToken);
        }

        if (request.LegalEntityId == Guid.Empty || request.OutputItemId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A rework production order requires a legal entity and an output item.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["outputItemId"] = "Required.",
                });
        }

        if (request.Quantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_PLANNED_QUANTITY_INVALID,
                "The rework production order quantity must be greater than zero.",
                new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
        }

        var plannedStart = Format.EnsureDate(request.PlannedStart, "plannedStart");
        var plannedFinish = Format.EnsureDate(request.PlannedFinish, "plannedFinish");

        if (plannedStart > plannedFinish)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                "Planned start is later than planned finish.",
                new Dictionary<string, string> { ["plannedFinish"] = "On or after plannedStart." });
        }

        var entity = await legalEntities.Get(request.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);
        var item = await ManufacturingItems.EnsureItemAsync(items, tenantId, request.OutputItemId, cancellationToken);
        var requestedUom = (request.Uom ?? "").Trim();

        if (requestedUom.Length is 0 or > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A rework production order requires a unit of measure of at most 16 characters.",
                new Dictionary<string, string> { ["uom"] = "Required, at most 16 characters." });
        }

        var plannedQuantity = await ManufacturingItems.BaseQuantityAsync(
            uomConverter,
            tenantId,
            item,
            request.Quantity,
            requestedUom,
            cancellationToken);

        if (plannedQuantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_PLANNED_QUANTITY_INVALID,
                "The rework production order quantity must be greater than zero.",
                new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
        }

        var definitions = await database.ProductionDefinitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ItemId == request.OutputItemId
                && x.Status == DefinitionStatuses.Active
                && (x.LegalEntityId == null || x.LegalEntityId == request.LegalEntityId))
            .ToListAsync(cancellationToken);

        var definitionIds = definitions.Select(x => x.Id).ToList();
        var activeRevisions = definitionIds.Count == 0
            ? []
            : await database.ProductionDefinitionRevisions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && definitionIds.Contains(x.DefinitionId)
                    && x.Status == RevisionStatuses.Active)
                .ToListAsync(cancellationToken);

        ProductionDefinition? definition = null;
        ProductionDefinitionRevision? revision = null;

        foreach (var candidate in definitions
            .OrderBy(x => string.Equals(x.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(x => x.Code, StringComparer.Ordinal)
            .ThenBy(x => x.Id))
        {
            var activeRevision = candidate.ActiveRevisionId is { } activeRevisionId
                ? activeRevisions.FirstOrDefault(x => x.DefinitionId == candidate.Id && x.Id == activeRevisionId)
                : null;

            if (activeRevision is not null && RevisionEffectivity.IsEffective(activeRevision, plannedStart))
            {
                definition = candidate;
                revision = activeRevision;
                break;
            }
        }

        if (definition is null || revision is null)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_BOM_REQUIRED,
                $"The item {item.Code} has no active production definition revision effective on {plannedStart:yyyy-MM-dd}.",
                new Dictionary<string, string>
                {
                    ["outputItemId"] = request.OutputItemId.ToString(),
                    ["plannedStart"] = plannedStart.ToString("yyyy-MM-dd"),
                });
        }

        FacilitySnapshot? facility;

        if (request.FacilityId is { } requestedFacilityId && requestedFacilityId != Guid.Empty)
        {
            facility = await facilities.Find(requestedFacilityId, cancellationToken);
        }
        else if (definition.FacilityId is { } definitionFacilityId)
        {
            facility = await facilities.Find(definitionFacilityId, cancellationToken);
        }
        else
        {
            facility = await facilities.FindActiveAsync(request.LegalEntityId, cancellationToken);
        }

        if (facility is null || !facility.IsActive || facility.LegalEntityId != request.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The rework production order requires an active facility of the legal entity.",
                new Dictionary<string, string>
                {
                    ["facilityId"] = "An active facility of the legal entity.",
                });
        }

        var nonconformanceNumber = (request.NonconformanceNumber ?? "").Trim();

        if (nonconformanceNumber.Length > 64)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The source nonconformance number may not exceed 64 characters.",
                new Dictionary<string, string> { ["nonconformanceNumber"] = "At most 64 characters." });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Manufacturing", "production_order", request.LegalEntityId),
            cancellationToken);

        var order = new ProductionOrder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            OrderNumber = allocated.Value,
            LegalEntityId = request.LegalEntityId,
            FacilityId = facility.FacilityId,
            DepartmentId = null,
            OutputItemId = request.OutputItemId,
            PlannedQuantity = plannedQuantity,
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
            CancellationReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
            ReworkOperationSequences = null,
            MaterialPlanId = null,
            SourceNonconformanceId = request.NonconformanceId is { } nonconformanceId && nonconformanceId != Guid.Empty
                ? nonconformanceId
                : null,
            SourceNonconformanceNumber = nonconformanceNumber.Length == 0 ? null : nonconformanceNumber,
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
            CreatedBy = actorUserId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ProductionOrders.Add(order);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = Operation,
            Key = idempotencyKey,
            ResourceId = order.Id,
            RequestFingerprint = fingerprint,
            CreatedAt = now,
        });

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
                    sourceNonconformanceId = order.SourceNonconformanceId,
                    sourceNonconformanceNumber = order.SourceNonconformanceNumber,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            var duplicate = await ManufacturingIdempotency.FindAsync(
                database,
                tenantId,
                Operation,
                idempotencyKey,
                cancellationToken);

            if (duplicate is not null)
            {
                return await ReplayAsync(database, tenantId, duplicate, fingerprint, cancellationToken);
            }

            throw;
        }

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
                    sourceNonconformanceId = order.SourceNonconformanceId,
                    sourceNonconformanceNumber = order.SourceNonconformanceNumber,
                }),
            cancellationToken);

        return new ReworkProductionOrderResult(order.Id, order.OrderNumber);
    }

    private static async Task<ReworkProductionOrderResult> ReplayAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IdempotencyKey existingKey,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        ManufacturingIdempotency.EnsureMatch(existingKey, fingerprint);

        var order = await ProductionOrderQueries.FindAsync(database, tenantId, existingKey.ResourceId, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key names a rework order that no longer exists.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for a missing resource." });

        return new ReworkProductionOrderResult(order.Id, order.OrderNumber);
    }
}
