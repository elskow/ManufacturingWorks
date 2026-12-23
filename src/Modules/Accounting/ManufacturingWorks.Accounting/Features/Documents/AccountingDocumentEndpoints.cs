using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class AccountingDocumentEndpoints
{
    internal static async Task<IResult> CustomerInvoiceDocument(
        Guid customerInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var invoice = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == customerInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, invoice.LegalEntityId, cancellationToken);
        EnsurePosted(invoice.Status, "customer invoice");

        var lines = await database.CustomerInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);
        var customer = await businessPartners.Find(tenantId, invoice.CustomerId, cancellationToken);
        var items = await LoadItemsAsync(itemCatalog, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var html = AccountingDocuments.CustomerInvoice(invoice, lines, entity, customer, items);

        context.SetVersionHeader(invoice.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    internal static async Task<IResult> CustomerCreditNoteDocument(
        Guid customerCreditNoteId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var note = await database.CustomerCreditNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == customerCreditNoteId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer credit note matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, note.LegalEntityId, cancellationToken);
        EnsurePosted(note.Status, "customer credit note");

        var lines = await database.CustomerCreditNoteLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CreditNoteId == note.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);
        var originalInvoice = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == note.CorrectsInvoiceId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, note.LegalEntityId, cancellationToken);
        var customer = await businessPartners.Find(tenantId, note.CustomerId, cancellationToken);
        var items = await LoadItemsAsync(
            itemCatalog,
            tenantId,
            lines.Where(x => x.ItemId is not null).Select(x => x.ItemId!.Value),
            cancellationToken);
        var html = AccountingDocuments.CustomerCreditNote(note, lines, originalInvoice, entity, customer, items);

        context.SetVersionHeader(note.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    internal static async Task<IResult> TaxInvoiceDocument(
        Guid taxInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var invoice = await database.TaxInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == taxInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, invoice.LegalEntityId, cancellationToken);

        var lines = await database.TaxInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.TaxInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);
        var items = await LoadItemsAsync(itemCatalog, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var html = AccountingDocuments.TaxInvoice(invoice, lines, entity, items);

        context.SetVersionHeader(invoice.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    internal static async Task<IResult> SupplierInvoiceDocument(
        Guid supplierInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var invoice = await database.SupplierInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == supplierInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier invoice matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, invoice.LegalEntityId, cancellationToken);
        EnsurePosted(invoice.Status, "supplier invoice");

        var lines = await database.SupplierInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);
        var supplier = await businessPartners.Find(tenantId, invoice.SupplierId, cancellationToken);
        var items = await LoadItemsAsync(itemCatalog, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var html = AccountingDocuments.SupplierInvoice(invoice, lines, entity, supplier, items);

        context.SetVersionHeader(invoice.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    private static void EnsurePosted(string status, string documentType)
    {
        if (status is SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid or SubledgerStatuses.Paid)
        {
            return;
        }

        throw new Rejection(
            RejectionCodes.DOCUMENT_NOT_POSTED,
            $"Only posted {documentType} documents can be printed.",
            new Dictionary<string, string> { ["status"] = status });
    }

    private static async Task AuthorizeReadAsync(
        IScopeAuthorizer scopeAuthorizer,
        SessionIdentity session,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        session.Demand(AccountingPermissions.Read);

        if (!await scopeAuthorizer.Allows(AccountingPermissions.Read, legalEntityId, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No document matches the identifier in the permitted legal-entity scope.");
        }
    }

    private static async Task<IReadOnlyDictionary<Guid, ItemSnapshot>> LoadItemsAsync(
        IItemCatalog itemCatalog,
        Guid tenantId,
        IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToList();
        IReadOnlyList<ItemSnapshot> items = ids.Count == 0
            ? []
            : await itemCatalog.GetMany(tenantId, ids, cancellationToken);

        return items.ToDictionary(x => x.ItemId);
    }
}
