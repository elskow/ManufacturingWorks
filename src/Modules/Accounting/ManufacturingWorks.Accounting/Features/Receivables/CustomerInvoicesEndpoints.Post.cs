using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerInvoicesEndpoints
{
    internal static Task<IResult> Post(
        Guid customerInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        SubledgerPostingWorkflow.PostAsync(
            database,
            scopeAuthorizer,
            legalEntities,
            fxRates,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            httpContext,
            new SubledgerPostConfig<CustomerInvoice, CustomerInvoiceView>(
                customerInvoiceId,
                [SubledgerDocuments.CustomerInvoice],
                "No customer invoice matches the identifier.",
                "The customer invoice is already posted.",
                "The customer invoice changed while the request was processed.",
                "The customer invoice was posted concurrently under another identity.",
                "accounting.customer_invoice.post",
                "CustomerInvoice",
                FindReadOnlyAsync: (db, tenantId, invoiceId, ct) =>
                    db.CustomerInvoices
                        .AsNoTracking()
                        .FirstOrDefaultAsync(
                            x => x.TenantId == tenantId && x.Id == invoiceId,
                            ct),
                LockAsync: Subledger.LockCustomerInvoiceAsync,
                GetLegalEntityId: invoice => invoice.LegalEntityId,
                GetStatus: invoice => invoice.Status,
                GetVersion: invoice => invoice.Version,
                GetJournalEntryId: invoice => invoice.JournalEntryId,
                GetCurrency: invoice => invoice.Currency,
                GetPostingDate: invoice => invoice.InvoiceDate,
                BuildViewAsync: (db, invoice, ct) => ViewAsync(db, invoice, ct),
                ExecuteAsync: async (invoice, context, ct) =>
                {
                    var lines = await database.CustomerInvoiceLines
                        .AsNoTracking()
                        .Where(x => x.TenantId == context.TenantId && x.CustomerInvoiceId == invoice.Id)
                        .OrderBy(x => x.LineNo)
                        .ToListAsync(ct);

                    if (lines.Count == 0)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_UNBALANCED,
                            "The customer invoice carries no lines.");
                    }

                    var result = await CustomerInvoicePosting.PostLockedAsync(
                        database,
                        numbering,
                        invoice,
                        lines,
                        context.TenantId,
                        context.UserId,
                        context.CorrelationId,
                        context.IdempotencyKey,
                        context.Now,
                        ct,
                        fx: context.Fx);

                    return new SubledgerPostOutcome<CustomerInvoiceView>(
                        result.Journal.Entry,
                        result.Invoice.Version,
                        new
                        {
                            invoice.Number,
                            status = result.Invoice.Status,
                            result.Invoice.OpenAmount,
                            journalEntryId = result.Journal.Entry.Id
                        },
                        await ViewAsync(database, result.Invoice, ct));
                }),
            cancellationToken);
}
