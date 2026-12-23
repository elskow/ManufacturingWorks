using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

public sealed class SalesAttachmentEntityValidator(SalesDbContext database) : IAttachmentEntityValidator
{
    public bool Supports(string entityType) => entityType switch
    {
        "sales.quotation" or "sales.order" or "sales.delivery" or "sales.return" => true,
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
            "sales.quotation" => await database.Quotations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "sales.order" => await database.SalesOrders
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "sales.delivery" => await database.DeliveryRequests
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "sales.return" => await database.SalesReturns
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
