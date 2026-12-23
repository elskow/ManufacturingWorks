using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

public sealed class ManufacturingAttachmentEntityValidator(ManufacturingDbContext database) : IAttachmentEntityValidator
{
    public bool Supports(string entityType) => entityType switch
    {
        "manufacturing.production_order" or "manufacturing.production_report" => true,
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
            "manufacturing.production_order" => await database.ProductionOrders
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "manufacturing.production_report" => await (
                    from report in database.ProductionReports.AsNoTracking()
                    join order in database.ProductionOrders.AsNoTracking()
                        on report.ProductionOrderId equals order.Id
                    where report.TenantId == tenantId && order.TenantId == tenantId && report.Id == entityId
                    select (Guid?)order.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };

        return legalEntityId is { } entity
            ? new AttachmentEntityScope("legal_entity", entity)
            : null;
    }
}
