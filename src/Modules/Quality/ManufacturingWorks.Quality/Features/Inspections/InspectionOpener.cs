using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

internal sealed record OpenInspectionCommand(
    Guid LegalEntityId,
    Guid ItemId,
    string SourceType,
    string SourceEventId,
    Guid? SourceDocumentId,
    Guid? LotId,
    QuantityPayload? Quantity,
    Guid? InspectionPlanId);

internal sealed record OpenedInspection(Inspection Inspection, bool Created);

internal static class InspectionOpener
{
    internal static async Task<OpenedInspection> OpenAsync(
        QualityDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        OpenInspectionCommand command,
        CancellationToken cancellationToken)
    {
        Format.EnsureIdentifier(command.ItemId, "itemId");
        Format.EnsureIdentifier(command.LegalEntityId, "legalEntityId");
        var sourceEventId = Guid.TryParse(command.SourceEventId, out var parsedEventId)
            ? parsedEventId.ToString()
            : command.SourceEventId;

        var entity = await legalEntities.Get(command.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        var item = await items.Get(tenantId, command.ItemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = command.ItemId.ToString() });
        }

        await items.GetCompanySettings(tenantId, command.ItemId, command.LegalEntityId, cancellationToken);

        var quantityPayload = command.Quantity;

        if (quantityPayload is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "An inspection requires the received quantity and its unit.",
                new Dictionary<string, string> { ["quantity"] = "Required." });
        }

        if (quantityPayload.Value is not null && string.IsNullOrWhiteSpace(quantityPayload.Uom))
        {
            quantityPayload = quantityPayload with { Uom = item.BaseUom };
        }

        var (quantity, uom) = QualityFormat.ParsePositiveQuantity(quantityPayload, "quantity");

        var existing = await database.Inspections
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SourceType == command.SourceType
                    && x.SourceEventId == sourceEventId
                    && x.ReinspectionOfInspectionId == null,
                cancellationToken);

        if (existing is not null)
        {
            return new OpenedInspection(existing, false);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var plan = await ResolvePlanAsync(database, tenantId, command, cancellationToken);

        var revision = await QualityPlans.FindRevisionAsync(
            database,
            tenantId,
            plan.Id,
            plan.CurrentRevisionId,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                "The inspection plan has no active revision.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });

        var characteristics = await database.InspectionCharacteristics
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ToListAsync(cancellationToken);

        if (characteristics.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                "The pinned inspection plan revision has no characteristics.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        var inspectionNumber = (await numbering.Allocate(
            new DocumentNumberRequest(QualityNumbers.Module, QualityNumbers.Inspection, command.LegalEntityId),
            cancellationToken)).Value;

        var inspection = new Inspection
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = command.LegalEntityId,
            ItemId = command.ItemId,
            InspectionNumber = inspectionNumber,
            InspectionPlanId = plan.Id,
            PlanRevisionId = revision.Id,
            SourceType = command.SourceType,
            SourceEventId = sourceEventId,
            SourceDocumentId = command.SourceDocumentId,
            ReinspectionOfInspectionId = null,
            LotId = command.LotId,
            Quantity = quantity,
            Uom = uom,
            SampleCount = revision.SampleSize ?? 1,
            Status = QualityStatuses.InspectionPending,
            InspectorId = null,
            OpenedAt = now,
            CompletedAt = null,
            Version = 1,
            ActorUserId = actorUserId,
            CorrelationId = correlationId
        };

        database.Inspections.Add(inspection);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "InspectionOpened",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    inspectionId = inspection.Id,
                    inspection.InspectionNumber,
                    inspection.SourceType,
                    sourceEventId,
                    inspection.SourceDocumentId,
                    inspection.LegalEntityId,
                    inspection.ItemId,
                    inspection.LotId,
                    inspection.InspectionPlanId,
                    inspection.PlanRevisionId,
                    inspection.Status,
                    inspection.Quantity,
                    inspection.Uom,
                    inspection.SampleCount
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
            database.ChangeTracker.Clear();

            var replay = await database.Inspections
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                        && x.SourceType == command.SourceType
                        && x.SourceEventId == sourceEventId
                        && x.ReinspectionOfInspectionId == null,
                    cancellationToken);

            if (replay is not null)
            {
                return new OpenedInspection(replay, false);
            }

            throw new Rejection(
                RejectionCodes.QUALITY_DUPLICATE_INSPECTION,
                "An inspection already exists for this source event or document.",
                new Dictionary<string, string> { ["sourceEventId"] = sourceEventId });
        }

        await auditTrail.Append(
            new AuditEntry(
                "opened",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                null,
                new
                {
                    inspection.InspectionNumber,
                    inspection.SourceType,
                    inspection.SourceEventId,
                    inspection.InspectionPlanId,
                    inspection.PlanRevisionId,
                    inspection.SampleCount
                }),
            cancellationToken);

        return new OpenedInspection(inspection, true);
    }

    private static async Task<InspectionPlan> ResolvePlanAsync(
        QualityDbContext database,
        Guid tenantId,
        OpenInspectionCommand command,
        CancellationToken cancellationToken)
    {
        var candidate = command.InspectionPlanId is { } planId
            ? await database.InspectionPlans
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == planId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection plan matches the identifier.")
            : await QualityPlans.FindActiveAsync(
                database,
                tenantId,
                command.ItemId,
                command.SourceType,
                command.LegalEntityId,
                cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                    "No active inspection plan covers this item, source type, and legal entity.",
                    new Dictionary<string, string> { ["itemId"] = command.ItemId.ToString() });

        var plan = await QualityPlans.LockAsync(database, tenantId, candidate.Id, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection plan matches the identifier.");

        if (plan.Status != QualityStatuses.PlanActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                "The inspection plan is not active.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        if (plan.ItemId != command.ItemId
            || plan.LegalEntityId != command.LegalEntityId
            || plan.SourceType != command.SourceType)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CONFLICT,
                "The inspection plan does not cover this item, source type, and legal entity.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        return plan;
    }
}
