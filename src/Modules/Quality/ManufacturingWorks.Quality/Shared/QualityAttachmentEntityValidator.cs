using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

public sealed class QualityAttachmentEntityValidator(QualityDbContext database) : IAttachmentEntityValidator
{
    public bool Supports(string entityType) => entityType switch
    {
        "quality.inspection_plan" or "quality.inspection" or "quality.nonconformance" or "quality.corrective_action" => true,
        _ => false,
    };

    public async Task<AttachmentEntityScope?> ResolveAsync(
        Guid tenantId,
        string entityType,
        Guid entityId,
        CancellationToken cancellationToken)
    {
        var legalEntityId = entityType switch
        {
            "quality.inspection_plan" => await database.InspectionPlans
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "quality.inspection" => await database.Inspections
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "quality.nonconformance" => await database.Nonconformances
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "quality.corrective_action" => await database.CorrectiveActions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };

        return legalEntityId is { } entity
            ? new AttachmentEntityScope("legal_entity", entity)
            : null;
    }
}
