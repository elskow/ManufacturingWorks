using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierNotesEndpoints
{
    internal static Task<IResult> Post(
        Guid supplierNoteId,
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
            new SubledgerPostConfig<SupplierNote, SupplierNoteView>(
                supplierNoteId,
                [SubledgerDocuments.SupplierCreditNote, SubledgerDocuments.SupplierDebitNote],
                "No supplier note matches the identifier.",
                "The supplier note is already posted.",
                "The supplier note or corrected invoice changed while the request was processed.",
                "The supplier note was posted concurrently under another identity.",
                "accounting.supplier_note.post",
                "SupplierNote",
                FindReadOnlyAsync: (db, tenantId, noteId, ct) =>
                    db.SupplierNotes
                        .AsNoTracking()
                        .FirstOrDefaultAsync(
                            x => x.TenantId == tenantId && x.Id == noteId,
                            ct),
                LockAsync: Subledger.LockSupplierNoteAsync,
                GetLegalEntityId: note => note.LegalEntityId,
                GetStatus: note => note.Status,
                GetVersion: note => note.Version,
                GetJournalEntryId: note => note.JournalEntryId,
                GetCurrency: note => note.Currency,
                GetPostingDate: note => note.NoteDate,
                BuildViewAsync: (db, note, ct) => SupplierNotes.ViewAsync(db, note, ct),
                ExecuteAsync: async (note, context, ct) =>
                {
                    var lines = await database.SupplierNoteLines
                        .AsNoTracking()
                        .Where(x => x.TenantId == context.TenantId && x.SupplierNoteId == note.Id)
                        .OrderBy(x => x.LineNo)
                        .ToListAsync(ct);

                    if (lines.Count == 0)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_UNBALANCED,
                            "The supplier note carries no lines.");
                    }

                    var isCredit = note.Kind == SupplierNoteKinds.Credit;
                    var invoice = SupplierNotes.RequireCorrectedInvoice(
                        await Subledger.LockSupplierInvoiceAsync(
                            database,
                            context.TenantId,
                            note.CorrectsInvoiceId,
                            ct),
                        note.CorrectsInvoiceId,
                        note.SupplierId,
                        note.LegalEntityId,
                        note.Currency,
                        isCredit);

                    if (isCredit && note.GrossAmount > invoice.OpenAmount)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE,
                            "A supplier credit note may not exceed the corrected invoice outstanding amount.",
                            new Dictionary<string, string>
                            {
                                ["correctsInvoiceId"] = invoice.Id.ToString(),
                                ["outstandingAmount"] = invoice.OpenAmount.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                                ["grossAmount"] = note.GrossAmount.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)
                            });
                    }

                    var taxRoutes = await TaxTransactions.ResolveRoutesAsync(
                        database,
                        context.TenantId,
                        note.LegalEntityId,
                        "input",
                        lines.Select(line => line.TaxCode),
                        ct);
                    string AccountRole(SupplierNoteLine line) =>
                        line.AccountRole.Length > 0 ? line.AccountRole : ControlRoles.Expense;
                    var roles = new List<string> { ControlRoles.Ap };
                    roles.AddRange(lines.Select(AccountRole).Distinct(StringComparer.Ordinal));
                    var accounts = await Subledger.ControlAccountsAsync(
                        database,
                        context.TenantId,
                        note.LegalEntityId,
                        roles,
                        ct);
                    var journalLines = new List<JournalLineInput>();
                    var partnerDimensions = new Dictionary<string, string>
                    {
                        [JournalDimensions.PartnerId] = note.SupplierId.ToString()
                    };

                    if (isCredit)
                    {
                        journalLines.Add(new JournalLineInput(
                            accounts[ControlRoles.Ap].Id,
                            note.GrossAmount,
                            0m,
                            $"{note.Number} AP reduction {invoice.Number}",
                            partnerDimensions));
                    }

                    foreach (var line in lines)
                    {
                        var role = AccountRole(line);
                        var description = $"{note.Number} {line.Description}";

                        if (line.NetAmount > 0m)
                        {
                            journalLines.Add(isCredit
                                ? Subledger.Credit(accounts[role], line.NetAmount, description)
                                : Subledger.Debit(accounts[role], line.NetAmount, description));
                        }

                        if (line.TaxAmount > 0m)
                        {
                            var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];
                            journalLines.Add(isCredit
                                ? new JournalLineInput(route.AccountId, 0m, line.TaxAmount, $"{note.Number} tax {line.TaxCode}")
                                : new JournalLineInput(route.AccountId, line.TaxAmount, 0m, $"{note.Number} tax {line.TaxCode}"));
                        }
                    }

                    if (!isCredit)
                    {
                        journalLines.Add(new JournalLineInput(
                            accounts[ControlRoles.Ap].Id,
                            0m,
                            note.GrossAmount,
                            $"{note.Number} AP increase {invoice.Number}",
                            partnerDimensions));
                    }

                    var documentType = SupplierNotes.DocumentType(note.Kind);
                    var journal = await Subledger.PostAsync(
                        database,
                        numbering,
                        new SubledgerPosting(
                            context.TenantId,
                            note.LegalEntityId,
                            note.NoteDate,
                            note.Currency,
                            $"Supplier {note.Kind} note {note.Number}",
                            new JournalSource("Accounting", documentType, note.Id, SupplierNotes.EventType(note.Kind)),
                            journalLines,
                            context.IdempotencyKey,
                            context.UserId,
                            context.CorrelationId,
                            context.Now,
                            Fx: context.Fx),
                        ct);

                    var sign = isCredit ? -1m : 1m;
                    TaxTransactions.AddRange(
                        database,
                        context.TenantId,
                        note.LegalEntityId,
                        journal.Entry.Id,
                        note.NoteDate,
                        lines.Select(line =>
                        {
                            var code = TaxTransactions.NormalizeCode(line.TaxCode);
                            var route = taxRoutes[code];

                            return new TaxTransactionDraft(
                                line.TaxCode ?? "",
                                line.TaxRate,
                                route.TaxCode?.Recoverable ?? false,
                                "input",
                                sign * line.NetAmount,
                                sign * line.TaxAmount,
                                line.Id,
                                line.LineNo,
                                documentType,
                                note.Id,
                                note.Number,
                                route.AccountId,
                                route.TaxCode?.Jurisdiction ?? "",
                                route.TaxCode?.ReportCode ?? "");
                        }).ToList(),
                        context.Now);

                    var nextOpen = isCredit
                        ? Math.Max(0m, Amounts.RoundMoney(invoice.OpenAmount - note.GrossAmount))
                        : Amounts.RoundMoney(invoice.OpenAmount + note.GrossAmount);
                    var nextStatus = isCredit
                        ? Subledger.InvoiceStatus(invoice.GrossAmount, nextOpen)
                        : nextOpen <= 0m
                            ? SubledgerStatuses.Paid
                            : nextOpen < invoice.GrossAmount || invoice.Status != SubledgerStatuses.Posted
                                ? SubledgerStatuses.PartiallyPaid
                                : SubledgerStatuses.Posted;
                    var updatedInvoice = invoice with
                    {
                        OpenAmount = nextOpen,
                        Status = nextStatus,
                        Version = invoice.Version + 1
                    };
                    database.Entry(invoice).CurrentValues.SetValues(updatedInvoice);

                    var posted = note with
                    {
                        Status = SubledgerStatuses.Posted,
                        JournalEntryId = journal.Entry.Id,
                        PostedAt = context.Now,
                        PostedByUserId = context.UserId,
                        Version = note.Version + 1
                    };
                    database.Entry(note).CurrentValues.SetValues(posted);

                    Subledger.Publish(
                        database,
                        context.TenantId,
                        "SupplierNotePosted",
                        eventId => new
                        {
                            eventId,
                            tenantId = context.TenantId,
                            legalEntityId = note.LegalEntityId,
                            supplierNoteId = note.Id,
                            supplierId = note.SupplierId,
                            correctsInvoiceId = note.CorrectsInvoiceId,
                            kind = note.Kind,
                            documentNumber = note.Number,
                            netAmount = note.NetAmount,
                            taxAmount = note.TaxAmount,
                            grossAmount = note.GrossAmount,
                            currencyCode = note.Currency,
                            journalEntryId = journal.Entry.Id,
                            invoiceOpenAmount = nextOpen,
                            invoiceStatus = nextStatus,
                            occurredAt = context.Now
                        },
                        context.Now,
                        context.CorrelationId);

                    return new SubledgerPostOutcome<SupplierNoteView>(
                        journal.Entry,
                        posted.Version,
                        new
                        {
                            note.Number,
                            note.Kind,
                            note.SupplierId,
                            note.CorrectsInvoiceId,
                            status = posted.Status,
                            journalEntryId = journal.Entry.Id,
                            invoiceOpenAmount = nextOpen,
                            invoiceStatus = nextStatus
                        },
                        await SupplierNotes.ViewAsync(database, posted, ct));
                }),
            cancellationToken);
}
