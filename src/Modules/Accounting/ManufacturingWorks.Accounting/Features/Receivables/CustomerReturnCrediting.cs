using System.Globalization;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed class CustomerReturnCrediting(
    AccountingDbContext database,
    ILegalEntityDirectory legalEntities,
    IExchangeRateReader fxRates,
    IBusinessPartnerDirectory partners,
    IDocumentNumbering numbering,
    IAuditTrail auditTrail) : ICustomerReturnCrediting
{
    public async Task<CustomerReturnCreditResult> CreditReturn(
        CustomerReturnCreditRequest request,
        CancellationToken cancellationToken)
    {
        var existing = await Subledger.FindIdempotencyAsync(
            database,
            request.TenantId,
            request.IdempotencyKey,
            SubledgerOperations.CustomerCreditNoteCreate,
            cancellationToken);

        if (existing is not null)
        {
            var note = await database.CustomerCreditNotes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == request.TenantId && x.Id == existing.DocumentId,
                    cancellationToken);

            if (note is not null)
            {
                return new CustomerReturnCreditResult(note.Id, note.Number);
            }
        }

        var invoice = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == request.TenantId
                && x.LegalEntityId == request.LegalEntityId
                && x.CustomerId == request.CustomerId
                && x.DeliveryId == request.DeliveryId
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid))
            .OrderByDescending(x => x.InvoiceDate)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (invoice is null)
        {
            return new CustomerReturnCreditResult(null, null);
        }

        var invoiceLines = await database.CustomerInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == request.TenantId && x.CustomerInvoiceId == invoice.Id)
            .ToListAsync(cancellationToken);

        var lines = new List<CustomerCreditNoteLineRequest>();

        foreach (var line in request.Lines)
        {
            var invoiceLine = invoiceLines.FirstOrDefault(x => x.ItemId == line.ItemId);

            if (invoiceLine is null)
            {
                continue;
            }

            lines.Add(new CustomerCreditNoteLineRequest(
                line.ItemId,
                line.Quantity,
                string.IsNullOrWhiteSpace(line.Uom) ? invoiceLine.Uom : line.Uom,
                new MoneyPayload(
                    invoiceLine.UnitPrice.ToString("0.0000", CultureInfo.InvariantCulture),
                    invoice.Currency),
                invoiceLine.TaxCode,
                invoiceLine.Description ?? $"Return {request.SalesReturnNumber}"));
        }

        if (lines.Count == 0)
        {
            return new CustomerReturnCreditResult(null, null);
        }

        try
        {
            var outcome = await CustomerCreditNoteWriter.CreateAsync(
                database,
                legalEntities,
                fxRates,
                partners,
                numbering,
                auditTrail,
                request.TenantId,
                request.ActorUserId,
                request.CorrelationId,
                DateTimeOffset.UtcNow,
                new CustomerCreditNoteCommand(
                    request.LegalEntityId,
                    request.CustomerId,
                    invoice.Id,
                    request.CreditDate,
                    invoice.Currency,
                    request.Reason,
                    lines,
                    request.IdempotencyKey),
                cancellationToken);

            return new CustomerReturnCreditResult(outcome.CreditNote.Id, outcome.CreditNote.Number);
        }
        catch (Rejection rejection) when (rejection.Code is
            "ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE"
            or "ACCOUNTING_CREDIT_NOTE_INVOICE_INVALID"
            or "ACCOUNTING_TAX_CODE_NOT_FOUND")
        {
            return new CustomerReturnCreditResult(null, null);
        }
    }
}
