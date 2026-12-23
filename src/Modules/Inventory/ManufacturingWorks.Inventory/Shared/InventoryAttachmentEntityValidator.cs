using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class InventoryAttachmentEntityValidator(InventoryDbContext database) : IAttachmentEntityValidator
{
    public bool Supports(string entityType) => entityType switch
    {
        "inventory.goods_issue" or "inventory.stock_transfer" or "inventory.stock_adjustment" or "inventory.cycle_count" => true,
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
            "inventory.goods_issue" => await database.StockPostings
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.Kind == "goods_issue"
                    && (x.Id == entityId || x.SourceId == entityId))
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "inventory.stock_transfer" => await database.StockTransfers
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "inventory.stock_adjustment" => await database.StockAdjustments
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => (Guid?)x.LegalEntityId)
                .FirstOrDefaultAsync(cancellationToken),
            "inventory.cycle_count" => await database.CycleCounts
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
