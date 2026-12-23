using ManufacturingWorks.Contracts.Quality;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

public sealed class ManufacturingQualityGate(QualityDbContext database) : IManufacturingQualityGate
{
    public async Task<ManufacturingQualityGateResult> FindOpenAsync(
        ManufacturingQualityGateQuery query,
        CancellationToken cancellationToken)
    {
        var inspections = await database.Inspections
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.ItemId == query.ItemId
                && (x.SourceDocumentId == query.SourceDocumentId
                    || (x.LotId != null && query.LotIds.Contains(x.LotId.Value))))
            .Select(x => new { x.Id, x.Status })
            .ToListAsync(cancellationToken);

        var inspectionIds = inspections.Select(x => x.Id).ToList();
        var openInspectionIds = inspections
            .Where(x => x.Status is QualityStatuses.InspectionPending
                or QualityStatuses.InspectionInProgress
                or QualityStatuses.InspectionFailed)
            .Select(x => x.Id)
            .ToList();
        var openNonconformanceIds = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.ItemId == query.ItemId
                && x.Status == QualityStatuses.NonconformanceOpen
                && ((x.LotId != null && query.LotIds.Contains(x.LotId.Value))
                    || (x.InspectionId != null && inspectionIds.Contains(x.InspectionId.Value))))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        return new ManufacturingQualityGateResult(openInspectionIds, openNonconformanceIds);
    }
}
