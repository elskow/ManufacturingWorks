using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class AccountingAttachmentEntityValidator(AccountingDbContext database) : IAttachmentEntityValidator
{
    public bool Supports(string entityType) => entityType switch
    {
        "accounting.journal_entry" or "accounting.supplier_invoice" or "accounting.customer_invoice" => true,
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
            "accounting.journal_entry" => await database.JournalEntries
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => new AttachmentEntityScope("legal_entity", x.LegalEntityId, x.Status == JournalStatuses.Draft))
                .FirstOrDefaultAsync(cancellationToken),
            "accounting.supplier_invoice" => await database.SupplierInvoices
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => new AttachmentEntityScope("legal_entity", x.LegalEntityId, x.Status == SubledgerStatuses.Draft))
                .FirstOrDefaultAsync(cancellationToken),
            "accounting.customer_invoice" => await database.CustomerInvoices
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == entityId)
                .Select(x => new AttachmentEntityScope("legal_entity", x.LegalEntityId, x.Status == SubledgerStatuses.Draft))
                .FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
    }
}
