using ManufacturingWorks.Contracts;
using System.Globalization;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record CustomerCreditNoteCommand(
    Guid LegalEntityId,
    Guid CustomerId,
    Guid CorrectsInvoiceId,
    DateOnly CreditDate,
    string? Currency,
    string? Reason,
    IReadOnlyList<CustomerCreditNoteLineRequest>? Lines,
    string IdempotencyKey,
    string RequestFingerprint);

internal sealed record CustomerCreditNoteOutcome(
    CustomerCreditNote CreditNote,
    IReadOnlyList<CustomerCreditNoteLine> Lines,
    JournalPosting? Journal);

internal static class CustomerCreditNoteWriter
{
    internal static async Task<CustomerCreditNoteOutcome> CreateAsync(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IBusinessPartnerDirectory partners,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        CustomerCreditNoteCommand command,
        CancellationToken cancellationToken)
    {
        var replay = await ReplayAsync(database, tenantId, command, cancellationToken);

        if (replay is not null)
        {
            return replay;
        }

        Format.EnsureIdentifier(command.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(command.CustomerId, "customerId");

        if (command.CorrectsInvoiceId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NOTE_SOURCE_REQUIRED,
                "A customer credit note requires the corrected invoice.",
                new Dictionary<string, string> { ["correctsInvoiceId"] = "Required." });
        }

        Subledger.EnsureDate(command.CreditDate, "creditDate");

        var entity = await legalEntities.Get(command.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(command.Currency, "currency");
        var fx = await Subledger.ResolveFxAsync(fxRates, tenantId, currency, entity.BaseCurrency, command.CreditDate, cancellationToken);

        var reason = Subledger.RequiredText(command.Reason, "reason", 512);

        var partner = await partners.Get(tenantId, command.CustomerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner is not a customer.");
        }

        var prepared = await CustomerCreditNotePosting.PrepareAsync(
            database,
            tenantId,
            command.LegalEntityId,
            currency,
            command.Lines,
            cancellationToken);

        var creditNoteId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockCustomerInvoiceAsync(
            database,
            tenantId,
            command.CorrectsInvoiceId,
            cancellationToken);

        var raced = await ReplayAsync(database, tenantId, command, cancellationToken);

        if (raced is not null)
        {
            return raced;
        }

        if (invoice is null
            || invoice.Status is not (SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid or SubledgerStatuses.Paid)
            || invoice.CustomerId != command.CustomerId
            || invoice.LegalEntityId != command.LegalEntityId
            || !string.Equals(invoice.Currency, currency, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CREDIT_NOTE_INVOICE_INVALID,
                "The corrected invoice must be posted, partially paid, or paid and match the credit note customer, legal entity, and currency.",
                new Dictionary<string, string> { ["correctsInvoiceId"] = command.CorrectsInvoiceId.ToString() });
        }

        var remaining = Amounts.RoundMoney(invoice.GrossAmount - invoice.CreditedAmount);

        if (prepared.GrossAmount > remaining)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE,
                "The credit note gross amount exceeds the invoice gross amount less the amount already credited.",
                new Dictionary<string, string>
                {
                    ["remainingCreditableAmount"] = remaining.ToString("0.0000", CultureInfo.InvariantCulture),
                });
        }

        var number = await Subledger.NumberAsync(
            database,
            numbering,
            SubledgerDocuments.CustomerCreditNote,
            command.LegalEntityId,
            cancellationToken);

        var taxRoutes = await TaxTransactions.ResolveRoutesAsync(
            database,
            tenantId,
            command.LegalEntityId,
            "output",
            prepared.Lines.Select(x => x.TaxCode),
            cancellationToken);
        var journal = await CustomerCreditNotePosting.PostJournalAsync(
            database,
            numbering,
            tenantId,
            command.LegalEntityId,
            creditNoteId,
            number,
            invoice.Number,
            command.CreditDate,
            currency,
            prepared,
            taxRoutes,
            actorUserId,
            correlationId,
            now,
            cancellationToken,
            fx);

        var creditNote = new CustomerCreditNote
        {
            Id = creditNoteId,
            TenantId = tenantId,
            LegalEntityId = command.LegalEntityId,
            CustomerId = command.CustomerId,
            Number = number,
            CorrectsInvoiceId = invoice.Id,
            CreditDate = command.CreditDate,
            Currency = currency,
            Reason = reason,
            Status = SubledgerStatuses.Posted,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = actorUserId,
            CreatedByUserId = actorUserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = CustomerCreditNotePosting.Lines(creditNoteId, tenantId, prepared);

        database.CustomerCreditNotes.Add(creditNote);
        database.CustomerCreditNoteLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            command.IdempotencyKey,
            SubledgerOperations.CustomerCreditNoteCreate,
            command.RequestFingerprint,
            creditNoteId,
            now);

        TaxTransactions.AddRange(
            database,
            tenantId,
            command.LegalEntityId,
            journal.Entry.Id,
            command.CreditDate,
            lines.Select(line =>
            {
                var taxCode = line.TaxCode ?? "";
                var route = taxRoutes[TaxTransactions.NormalizeCode(taxCode)];
                var preparedLine = prepared.Lines[line.LineNo - 1];

                return new TaxTransactionDraft(
                    taxCode,
                    preparedLine.TaxRate,
                    route.TaxCode?.Recoverable ?? false,
                    "output",
                    -line.NetAmount,
                    -line.TaxAmount,
                    line.Id,
                    line.LineNo,
                    SubledgerDocuments.CustomerCreditNote,
                    creditNoteId,
                    number,
                    route.AccountId,
                    route.TaxCode?.Jurisdiction ?? "",
                    route.TaxCode?.ReportCode ?? "");
            }).ToList(),
            now);

        var nextOpen = Math.Max(0m, Amounts.RoundMoney(invoice.OpenAmount - prepared.GrossAmount));
        var creditedInvoice = invoice with
        {
            CreditedAmount = Amounts.RoundMoney(invoice.CreditedAmount + prepared.GrossAmount),
            OpenAmount = nextOpen,
            Status = Subledger.InvoiceStatus(invoice.GrossAmount, nextOpen),
            Version = invoice.Version + 1,
        };

        database.Entry(invoice).CurrentValues.SetValues(creditedInvoice);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CustomerCreditNotePosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = creditNote.LegalEntityId,
                    customerCreditNoteId = creditNote.Id,
                    customerId = creditNote.CustomerId,
                    correctsInvoiceId = creditNote.CorrectsInvoiceId,
                    documentNumber = creditNote.Number,
                    netAmount = creditNote.NetAmount,
                    taxAmount = creditNote.TaxAmount,
                    grossAmount = creditNote.GrossAmount,
                    currencyCode = creditNote.Currency,
                    invoiceStatus = creditedInvoice.Status,
                    occurredAt = now,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The corrected customer invoice changed while the credit note was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var claimed = await ReplayAsync(database, tenantId, command, cancellationToken);

            if (claimed is not null)
            {
                return claimed;
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The customer credit note was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(auditTrail, journal.Entry, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.customer_credit_note.post",
                "CustomerCreditNote",
                creditNote.Id,
                creditNote.LegalEntityId,
                null,
                new
                {
                    creditNote.Number,
                    creditNote.CustomerId,
                    creditNote.CorrectsInvoiceId,
                    creditNote.Currency,
                    creditNote.NetAmount,
                    creditNote.TaxAmount,
                    creditNote.GrossAmount,
                    creditNote.Status,
                    journalEntryId = journal.Entry.Id,
                }),
            cancellationToken);

        return new CustomerCreditNoteOutcome(creditNote, lines, journal);
    }

    private static async Task<CustomerCreditNoteOutcome?> ReplayAsync(
        AccountingDbContext database,
        Guid tenantId,
        CustomerCreditNoteCommand command,
        CancellationToken cancellationToken)
    {
        var key = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            command.IdempotencyKey,
            SubledgerOperations.CustomerCreditNoteCreate,
            command.RequestFingerprint,
            cancellationToken);

        if (key is null)
        {
            return null;
        }

        var note = await database.CustomerCreditNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == key.DocumentId,
                cancellationToken);

        if (note is null)
        {
            return null;
        }

        var lines = await database.CustomerCreditNoteLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CreditNoteId == note.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return new CustomerCreditNoteOutcome(note, lines, null);
    }
}
