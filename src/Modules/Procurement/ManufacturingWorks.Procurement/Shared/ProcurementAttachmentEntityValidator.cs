using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class ProcurementAttachmentEntityValidator(ProcurementDbContext database) : IAttachmentEntityValidator
{
    public bool Supports(string entityType) => entityType switch
    {
        "inventory.goods_receipt" or "procurement.purchase_order" or "procurement.purchase_return" => true,
        _ => false,
    };

    public async Task<AttachmentEntityScope?> ResolveAsync(
        Guid tenantId,
        string entityType,
        Guid entityId,
        CancellationToken cancellationToken)
    {
        return entityType switch
        {
            "inventory.goods_receipt" => await database.GoodsReceipts
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => new AttachmentEntityScope("legal_entity", x.LegalEntityId))
                .FirstOrDefaultAsync(cancellationToken),
            "procurement.purchase_order" => await database.PurchaseOrders
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => new AttachmentEntityScope("legal_entity", x.LegalEntityId, x.Status == PurchaseOrderStatuses.Draft))
                .FirstOrDefaultAsync(cancellationToken),
            "procurement.purchase_return" => await database.PurchaseReturns
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => new AttachmentEntityScope("legal_entity", x.LegalEntityId, x.Status == PurchaseReturnStatuses.Draft))
                .FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
    }
}
