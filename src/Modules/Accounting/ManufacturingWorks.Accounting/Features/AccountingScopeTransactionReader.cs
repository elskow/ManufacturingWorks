using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed class AccountingScopeTransactionReader(AccountingDbContext database) : IOpenScopeTransactionReader
{
    public async Task<IReadOnlyList<OpenScopeDocument>> FindOpenAsync(
        Guid tenantId,
        ScopeType scopeType,
        Guid scopeId,
        CancellationToken cancellationToken)
    {
        var documents = new List<OpenScopeDocument>();

        if (scopeType != ScopeType.LegalEntity)
        {
            return documents;
        }

        var journals = await database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == JournalStatuses.Draft)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(journals.Select(x => Document("journal_entry", x.Id, x.Number, x.Status)));

        var supplierInvoices = await database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == SubledgerStatuses.Draft)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(supplierInvoices.Select(x => Document("supplier_invoice", x.Id, x.Number, x.Status)));

        var supplierNotes = await database.SupplierNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == SubledgerStatuses.Draft)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(supplierNotes.Select(x => Document("supplier_note", x.Id, x.Number, x.Status)));

        var supplierPayments = await database.SupplierPayments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == SubledgerStatuses.Draft)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(supplierPayments.Select(x => Document("supplier_payment", x.Id, x.Number, x.Status)));

        var customerInvoices = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == SubledgerStatuses.Draft)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(customerInvoices.Select(x => Document("customer_invoice", x.Id, x.Number, x.Status)));

        var customerCreditNotes = await database.CustomerCreditNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == SubledgerStatuses.Draft)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(customerCreditNotes.Select(x => Document("customer_credit_note", x.Id, x.Number, x.Status)));

        var customerReceipts = await database.CustomerReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == SubledgerStatuses.Draft)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(customerReceipts.Select(x => Document("customer_receipt", x.Id, x.Number, x.Status)));

        var statements = await database.BankStatements
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == SubledgerStatuses.Open)
            .Select(x => new { x.Id, x.BankAccountCode, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(statements.Select(x => Document(
            "bank_statement",
            x.Id,
            $"{x.BankAccountCode}-{x.Id:N}",
            x.Status)));

        return documents;
    }

    private static OpenScopeDocument Document(string documentType, Guid id, string documentNumber, string status) => new(
        "Accounting",
        documentType,
        id,
        string.IsNullOrWhiteSpace(documentNumber) ? id.ToString() : documentNumber,
        status);
}
