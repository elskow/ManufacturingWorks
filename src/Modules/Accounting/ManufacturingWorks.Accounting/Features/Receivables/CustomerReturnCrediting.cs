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
        var requestFingerprint = Subledger.RequestFingerprint(new
        {
            request.TenantId,
            request.ActorUserId,
            request.LegalEntityId,
            request.CustomerId,
            request.DeliveryId,
            request.SalesReturnId,
            request.SalesReturnNumber,
            request.Lines,
            request.Currency,
            request.CreditDate,
            request.Reason,
        });

        var existing = await Subledger.FindIdempotencyAsync(
            database,
            request.TenantId,
            request.IdempotencyKey,
            SubledgerOperations.CustomerCreditNoteCreate,
            requestFingerprint,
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
                && (x.Status == SubledgerStatuses.Posted
                    || x.Status == SubledgerStatuses.PartiallyPaid
                    || x.Status == SubledgerStatuses.Paid))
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
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        var creditNoteIds = await database.CustomerCreditNotes
            .AsNoTracking()
            .Where(x => x.TenantId == request.TenantId && x.CorrectsInvoiceId == invoice.Id)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var creditedLines = creditNoteIds.Count == 0
            ? new List<CustomerCreditNoteLine>()
            : await database.CustomerCreditNoteLines
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId && creditNoteIds.Contains(x.CreditNoteId))
                .ToListAsync(cancellationToken);
        var creditedByItem = creditedLines
            .Select(x => new { ItemId = x.ItemId ?? Guid.Empty, Quantity = x.Quantity ?? 0m })
            .Where(x => x.ItemId != Guid.Empty && x.Quantity > 0m)
            .GroupBy(x => x.ItemId)
            .ToDictionary(
                group => group.Key,
                group => Amounts.RoundQuantity(group.Sum(x => x.Quantity)));
        var remaining = RemainingQuantities(invoiceLines, creditedByItem);
        var lines = new List<CustomerCreditNoteLineRequest>();

        foreach (var line in request.Lines)
        {
            var requested = Amounts.RoundQuantity(line.Quantity);

            if (requested <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A return credit line requires a quantity greater than zero.",
                    new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
            }

            var candidates = invoiceLines
                .Where(x => x.ItemId == line.ItemId && remaining.GetValueOrDefault(x.Id) > 0m)
                .OrderBy(x => x.LineNo)
                .ToList();

            if (candidates.Count == 0)
            {
                continue;
            }

            var duplicateItemLines = invoiceLines.Count(x => x.ItemId == line.ItemId) > 1;
            var availableQuantity = Amounts.RoundQuantity(candidates.Sum(x => remaining[x.Id]));
            var pending = requested;
            var baseDescription = $"Return {request.SalesReturnNumber}";

            foreach (var invoiceLine in candidates)
            {
                if (pending <= 0m)
                {
                    break;
                }

                var available = remaining[invoiceLine.Id];
                var take = Amounts.RoundQuantity(Math.Min(available, pending));

                if (take <= 0m)
                {
                    continue;
                }

                remaining[invoiceLine.Id] = Amounts.RoundQuantity(available - take);
                pending = Amounts.RoundQuantity(pending - take);
                var sourceDescription = string.IsNullOrWhiteSpace(invoiceLine.Description)
                    ? baseDescription
                    : invoiceLine.Description;
                var description = BuildDescription(sourceDescription, invoiceLine.LineNo, duplicateItemLines);

                lines.Add(new CustomerCreditNoteLineRequest(
                    line.ItemId,
                    take,
                    string.IsNullOrWhiteSpace(line.Uom) ? invoiceLine.Uom : line.Uom,
                    new MoneyPayload(
                        invoiceLine.UnitPrice.ToString("0.0000", CultureInfo.InvariantCulture),
                        invoice.Currency),
                    invoiceLine.TaxCode,
                    description));
            }

            if (pending > 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE,
                    "The return quantity exceeds the remaining creditable quantity on the invoice lines for the item.",
                    new Dictionary<string, string>
                    {
                        ["itemId"] = line.ItemId.ToString(),
                        ["requestedQuantity"] = requested.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["remainingQuantity"] = availableQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    });
            }
        }

        if (lines.Count == 0)
        {
            return new CustomerReturnCreditResult(null, null);
        }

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
                request.IdempotencyKey,
                requestFingerprint),
            cancellationToken);

        return new CustomerReturnCreditResult(outcome.CreditNote.Id, outcome.CreditNote.Number);
    }

    private static Dictionary<Guid, decimal> RemainingQuantities(
        IReadOnlyList<CustomerInvoiceLine> invoiceLines,
        IReadOnlyDictionary<Guid, decimal> creditedByItem)
    {
        var remaining = new Dictionary<Guid, decimal>();

        foreach (var group in invoiceLines.GroupBy(x => x.ItemId))
        {
            var credited = creditedByItem.GetValueOrDefault(group.Key);

            foreach (var line in group.OrderBy(x => x.LineNo))
            {
                var consumed = Math.Min(line.Quantity, credited);
                credited = Amounts.RoundQuantity(credited - consumed);
                remaining[line.Id] = Amounts.RoundQuantity(line.Quantity - consumed);
            }
        }

        return remaining;
    }

    private static string BuildDescription(string source, int lineNo, bool exposeLine)
    {
        const int maxLength = 256;

        if (!exposeLine)
        {
            return source.Length <= maxLength ? source : source[..maxLength];
        }

        var suffix = string.Create(CultureInfo.InvariantCulture, $" (invoice line {lineNo})");
        var limit = maxLength - suffix.Length;
        var text = source.Length <= limit ? source : source[..limit];

        return text + suffix;
    }
}
