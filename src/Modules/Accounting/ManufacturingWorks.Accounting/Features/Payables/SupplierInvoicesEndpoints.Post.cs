using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierInvoicesEndpoints
{
    internal static Task<IResult> Post(
        Guid supplierInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IPurchaseOrderInvoicing purchaseOrderInvoicing,
        IProcurementMatching procurementMatching,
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
            new SubledgerPostConfig<SupplierInvoice, SupplierInvoiceView>(
                supplierInvoiceId,
                [SubledgerDocuments.SupplierInvoice],
                "No supplier invoice matches the identifier.",
                "The supplier invoice is already posted.",
                "The supplier invoice changed while the request was processed.",
                "The supplier invoice was posted concurrently under another identity.",
                "accounting.supplier_invoice.post",
                "SupplierInvoice",
                FindReadOnlyAsync: (db, tenantId, invoiceId, ct) =>
                    db.SupplierInvoices
                        .AsNoTracking()
                        .FirstOrDefaultAsync(
                            x => x.TenantId == tenantId && x.Id == invoiceId,
                            ct),
                LockAsync: Subledger.LockSupplierInvoiceAsync,
                GetLegalEntityId: invoice => invoice.LegalEntityId,
                GetStatus: invoice => invoice.Status,
                GetVersion: invoice => invoice.Version,
                GetJournalEntryId: invoice => invoice.JournalEntryId,
                GetCurrency: invoice => invoice.Currency,
                GetPostingDate: invoice => invoice.InvoiceDate,
                BuildViewAsync: async (db, invoice, ct) =>
                {
                    var lines = await db.SupplierInvoiceLines
                        .AsNoTracking()
                        .Where(x => x.TenantId == invoice.TenantId && x.SupplierInvoiceId == invoice.Id)
                        .OrderBy(x => x.LineNo)
                        .ToListAsync(ct);

                    await RecordMatchAsync(purchaseOrderInvoicing, invoice.TenantId, invoice, lines, ct);

                    return View(invoice, lines, false);
                },
                ExecuteAsync: async (invoice, context, ct) =>
                {
                    var lines = await database.SupplierInvoiceLines
                        .AsNoTracking()
                        .Where(x => x.TenantId == context.TenantId && x.SupplierInvoiceId == invoice.Id)
                        .OrderBy(x => x.LineNo)
                        .ToListAsync(ct);

                    if (lines.Count == 0)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_UNBALANCED,
                            "The supplier invoice carries no lines.");
                    }

                    var matchResult = await procurementMatching.Evaluate(
                        MatchRequest(context.TenantId, invoice, lines),
                        ct);

                    if (matchResult.Status == "exception")
                    {
                        throw MatchExceptionOpen(matchResult);
                    }

                    var taxRoutes = await TaxTransactions.ResolveRoutesAsync(
                        database,
                        context.TenantId,
                        invoice.LegalEntityId,
                        "input",
                        lines.Select(x => x.TaxCode),
                        ct);
                    var roles = new List<string> { ControlRoles.Ap };
                    roles.AddRange(lines
                        .Select(x => EffectiveAccountRole(x.AccountRole, invoice))
                        .Distinct(StringComparer.Ordinal));
                    var accounts = await Subledger.ControlAccountsAsync(
                        database,
                        context.TenantId,
                        invoice.LegalEntityId,
                        roles,
                        ct);

                    var journalLines = new List<JournalLineInput>(lines.Count * 2 + 1);

                    foreach (var line in lines)
                    {
                        var role = EffectiveAccountRole(line.AccountRole, invoice);
                        var debitAccount = accounts[role];

                        if (line.NetAmount > 0m)
                        {
                            journalLines.Add(Subledger.Debit(
                                debitAccount,
                                line.NetAmount,
                                $"{invoice.Number} {line.Description ?? line.ItemId.ToString()}"));
                        }

                        if (line.TaxAmount > 0m)
                        {
                            var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];
                            journalLines.Add(new JournalLineInput(
                                route.AccountId,
                                line.TaxAmount,
                                0m,
                                $"{invoice.Number} tax {line.TaxCode}"));
                        }
                    }

                    journalLines.Add(Subledger.Credit(
                        accounts[ControlRoles.Ap],
                        invoice.GrossAmount,
                        $"{invoice.Number} {invoice.SupplierInvoiceNumber}"));

                    var journal = await Subledger.PostAsync(
                        database,
                        numbering,
                        new SubledgerPosting(
                            context.TenantId,
                            invoice.LegalEntityId,
                            invoice.InvoiceDate,
                            invoice.Currency,
                            $"Supplier invoice {invoice.Number}",
                            new JournalSource(
                                "Accounting",
                                SubledgerDocuments.SupplierInvoice,
                                invoice.Id,
                                SubledgerEvents.SupplierInvoicePosted,
                                MatchReferenceId: matchResult.Id),
                            journalLines,
                            context.IdempotencyKey,
                            context.UserId,
                            context.CorrelationId,
                            context.Now,
                            Fx: context.Fx),
                        ct);

                    var postedInvoice = invoice with
                    {
                        Status = SubledgerStatuses.Posted,
                        OpenAmount = invoice.GrossAmount,
                        MatchReferenceId = matchResult.Id,
                        JournalEntryId = journal.Entry.Id,
                        PostedAt = context.Now,
                        PostedByUserId = context.UserId,
                        Version = invoice.Version + 1
                    };

                    database.Entry(invoice).CurrentValues.SetValues(postedInvoice);

                    TaxTransactions.AddRange(
                        database,
                        context.TenantId,
                        invoice.LegalEntityId,
                        journal.Entry.Id,
                        invoice.InvoiceDate,
                        lines.Select(line =>
                        {
                            var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];

                            return new TaxTransactionDraft(
                                line.TaxCode,
                                line.TaxRate,
                                route.TaxCode?.Recoverable ?? false,
                                "input",
                                line.NetAmount,
                                line.TaxAmount,
                                line.Id,
                                line.LineNo,
                                SubledgerDocuments.SupplierInvoice,
                                invoice.Id,
                                invoice.Number,
                                route.AccountId,
                                route.TaxCode?.Jurisdiction ?? "",
                                route.TaxCode?.ReportCode ?? "");
                        }).ToList(),
                        context.Now);

                    Subledger.Publish(
                        database,
                        context.TenantId,
                        "SupplierInvoicePosted",
                        eventId => new
                        {
                            eventId,
                            tenantId = context.TenantId,
                            legalEntityId = invoice.LegalEntityId,
                            supplierInvoiceId = invoice.Id,
                            supplierId = invoice.SupplierId,
                            supplierInvoiceNumber = invoice.SupplierInvoiceNumber,
                            documentNumber = invoice.Number,
                            outstandingAmount = invoice.GrossAmount,
                            currencyCode = invoice.Currency,
                            dueDate = invoice.DueDate,
                            occurredAt = context.Now
                        },
                        context.Now,
                        context.CorrelationId);

                    await RecordMatchAsync(
                        purchaseOrderInvoicing,
                        context.TenantId,
                        postedInvoice,
                        lines,
                        ct);

                    return new SubledgerPostOutcome<SupplierInvoiceView>(
                        journal.Entry,
                        postedInvoice.Version,
                        new
                        {
                            invoice.Number,
                            status = postedInvoice.Status,
                            postedInvoice.OpenAmount,
                            journalEntryId = journal.Entry.Id
                        },
                        await ViewAsync(database, postedInvoice, false, ct));
                }),
            cancellationToken);

    private static SupplierInvoiceMatchRequest MatchRequest(
        Guid tenantId,
        SupplierInvoice invoice,
        IReadOnlyList<SupplierInvoiceLine> lines) => new(
        tenantId, invoice.Id, invoice.SupplierInvoiceNumber, invoice.LegalEntityId, invoice.SupplierId,
        invoice.PurchaseOrderId, invoice.GoodsReceiptId,
        lines.Select(x => new SupplierInvoiceLineMatch(x.ItemId, x.Quantity, x.UnitPrice, x.Uom, x.Id)).ToList(),
        invoice.Currency, invoice.InvoiceDate);

    private static async Task RecordMatchAsync(
        IPurchaseOrderInvoicing purchaseOrderInvoicing,
        Guid tenantId,
        SupplierInvoice invoice,
        IReadOnlyList<SupplierInvoiceLine> lines,
        CancellationToken cancellationToken)
    {
        if (invoice.PurchaseOrderId is null && invoice.GoodsReceiptId is null)
        {
            return;
        }

        await purchaseOrderInvoicing.RecordSupplierInvoice(
            MatchRequest(tenantId, invoice, lines),
            cancellationToken);
    }

    private static Rejection MatchExceptionOpen(MatchResult matchResult)
    {
        var exceptionLines = matchResult.Lines
            .Where(x => x.Status == "exception")
            .Select(x => x.PurchaseOrderLineId?.ToString() ?? x.ItemId.ToString())
            .ToList();

        return new Rejection(
            RejectionCodes.PROCUREMENT_MATCH_EXCEPTION_OPEN,
            "The supplier invoice has an open three-way match exception. Clear it through the procurement match endpoint before posting.",
            new Dictionary<string, string> { ["matchResultId"] = matchResult.Id.ToString(), ["supplierInvoiceId"] = matchResult.SupplierInvoiceId.ToString(), ["exceptionLines"] = string.Join(",", exceptionLines) });
    }
}
