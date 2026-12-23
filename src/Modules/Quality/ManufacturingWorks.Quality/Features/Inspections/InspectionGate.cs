using System.Globalization;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

public sealed class InspectionGate(
    QualityDbContext database,
    IItemCatalog items,
    ILegalEntityDirectory legalEntities,
    IDocumentNumbering numbering,
    IAuditTrail auditTrail,
    IHttpContextAccessor httpContextAccessor) : IInspectionGate
{
    public async Task<InspectionRequirement> RequiresInspection(
        Guid itemId,
        InspectionSourceType sourceType,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = QualityRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var source = QualitySourceTypes.FromContract(sourceType);

        var plan = await QualityPlans.FindActiveAsync(
            database,
            tenantId,
            itemId,
            source,
            legalEntityId,
            cancellationToken);

        return plan is null
            ? new InspectionRequirement(false)
            : new InspectionRequirement(true, plan.Id, PlanRevisionId: plan.CurrentRevisionId);
    }

    public async Task<Guid?> OpenInspection(
        OpenInspectionRequest request,
        CancellationToken cancellationToken)
    {
        var session = QualityRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var source = QualitySourceTypes.FromContract(request.SourceType);
        var sourceEventId = Guid.TryParse(request.SourceEventId, out var parsedEventId)
            ? parsedEventId.ToString()
            : request.SourceEventId;

        var existing = await database.Inspections
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SourceType == source
                    && x.SourceEventId == sourceEventId
                    && x.ReinspectionOfInspectionId == null,
                cancellationToken);

        if (existing is not null)
        {
            return existing.Id;
        }

        try
        {
            var opened = await InspectionOpener.OpenAsync(
                database,
                items,
                legalEntities,
                numbering,
                auditTrail,
                tenantId,
                session.UserId,
                QualityRequestContext.CorrelationId(httpContextAccessor.HttpContext),
                DateTimeOffset.UtcNow,
                new OpenInspectionCommand(
                    request.LegalEntityId,
                    request.ItemId,
                    source,
                    sourceEventId,
                    request.SourceDocumentId,
                    request.LotId,
                    request.Quantity is { } quantity
                        ? new QuantityPayload(
                            quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                            request.Uom)
                        : null,
                    request.InspectionPlanId),
                cancellationToken);

            return opened.Inspection.Id;
        }
        catch (Rejection rejection) when (rejection.Code is
            "QUALITY_PLAN_NOT_ACTIVE"
            or "QUALITY_PLAN_CONFLICT"
            or "QUALITY_PLAN_CHARACTERISTIC_REQUIRED")
        {
            return null;
        }
    }
}
