using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record CustomerCreditNoteLineRequest(
    Guid? ItemId,
    decimal? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? TaxCode,
    string? Description);

internal sealed record CustomerCreditNoteCreateRequest(
    Guid CustomerId,
    Guid LegalEntityId,
    Guid CorrectsInvoiceId,
    DateOnly CreditDate,
    string? Currency,
    string? Reason,
    List<CustomerCreditNoteLineRequest>? Lines);

internal sealed record CustomerCreditNoteLineView(
    Guid Id,
    Guid? ItemId,
    string Description,
    decimal? Quantity,
    string? Uom,
    MoneyView? UnitPrice,
    string? TaxCode,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount);

internal sealed record CustomerCreditNoteView(
    Guid Id,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid CorrectsInvoiceId,
    DateOnly CreditDate,
    string Currency,
    string Reason,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerCreditNoteLineView> Lines);

internal sealed record PreparedCustomerCreditNoteLine(
    Guid? ItemId,
    string Description,
    decimal Quantity,
    string? Uom,
    decimal UnitPrice,
    string TaxCode,
    decimal TaxRate,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record PreparedCustomerCreditNote(
    IReadOnlyList<PreparedCustomerCreditNoteLine> Lines,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal static partial class CustomerCreditNotesEndpoints
{

    private static async Task<IResult?> ReplayAsync(
        AccountingDbContext database,
        Guid tenantId,
        IdempotencyKey? idempotent,
        CustomerCreditNoteCreateRequest body,
        CancellationToken cancellationToken)
    {
        if (idempotent is null)
        {
            return null;
        }

        var stored = await database.CustomerCreditNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer credit note matches the idempotency key.");

        var storedLines = await CustomerCreditNotePosting.LinesAsync(
            database,
            tenantId,
            [stored.Id],
            cancellationToken);

        var rows = storedLines.GetValueOrDefault(stored.Id) ?? [];

        if (!Matches(stored, rows, body))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key was already used by a different customer credit note.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used with different content." });
        }

        return Results.Ok(View(stored, rows));
    }

    private static async Task<CustomerCreditNoteView> ViewAsync(
        AccountingDbContext database,
        CustomerCreditNote note,
        CancellationToken cancellationToken)
    {
        var lines = await CustomerCreditNotePosting.LinesAsync(
            database,
            note.TenantId,
            [note.Id],
            cancellationToken);

        return View(note, lines.GetValueOrDefault(note.Id) ?? []);
    }

    private static CustomerCreditNoteView View(
        CustomerCreditNote note,
        IReadOnlyList<CustomerCreditNoteLine> lines) => new(
        note.Id,
        note.Number,
        note.LegalEntityId,
        note.CustomerId,
        note.CorrectsInvoiceId,
        note.CreditDate,
        note.Currency,
        note.Reason,
        note.Status,
        Format.Money(note.NetAmount, note.Currency),
        Format.Money(note.TaxAmount, note.Currency),
        Format.Money(note.GrossAmount, note.Currency),
        note.JournalEntryId,
        note.PostedAt,
        note.Version,
        lines.Select(line => new CustomerCreditNoteLineView(
            line.Id,
            line.ItemId,
            line.Description,
            line.Quantity,
            line.Uom,
            line.UnitPrice is { } unitPrice ? Format.Money(unitPrice, note.Currency) : null,
            line.TaxCode,
            Format.Money(line.NetAmount, note.Currency),
            Format.Money(line.TaxAmount, note.Currency),
            Format.Money(line.GrossAmount, note.Currency))).ToList());

    private static bool Matches(
        CustomerCreditNote note,
        IReadOnlyList<CustomerCreditNoteLine> lines,
        CustomerCreditNoteCreateRequest body)
    {
        var currency = (body.Currency ?? "").Trim().ToUpperInvariant();
        var reason = (body.Reason ?? "").Trim();

        if (note.CustomerId != body.CustomerId
            || note.LegalEntityId != body.LegalEntityId
            || note.CorrectsInvoiceId != body.CorrectsInvoiceId
            || note.CreditDate != body.CreditDate
            || !string.Equals(note.Currency, currency, StringComparison.Ordinal)
            || !string.Equals(note.Reason, reason, StringComparison.Ordinal))
        {
            return false;
        }

        var requested = body.Lines;

        if (requested is null || requested.Count != lines.Count)
        {
            return false;
        }

        for (var index = 0; index < requested.Count; index++)
        {
            var line = requested[index];

            if (line is null)
            {
                return false;
            }

            var stored = lines[index];

            if (stored.LineNo != index + 1
                || CustomerCreditNotePosting.NormalizeItemId(line.ItemId) != stored.ItemId
                || !SameOptionalText(line.Description, stored.Description)
                || line.Quantity is not { } quantity
                || Amounts.RoundQuantity(quantity) != stored.Quantity
                || !SameOptionalText(line.Uom, stored.Uom)
                || stored.UnitPrice is not { } unitPrice
                || RequestAmount(line.UnitPrice) != unitPrice
                || !SamePayloadCurrency(line.UnitPrice, note.Currency)
                || !string.Equals((line.TaxCode ?? "").Trim().ToUpperInvariant(), stored.TaxCode, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameOptionalText(string? requested, string? stored)
    {
        var normalized = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim();
        return string.Equals(normalized, stored, StringComparison.Ordinal);
    }

    private static bool SamePayloadCurrency(MoneyPayload? payload, string currency)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.Currency))
        {
            return true;
        }

        return string.Equals(
            payload.Currency.Trim().ToUpperInvariant(),
            currency,
            StringComparison.Ordinal);
    }

    private static IResult Conflict(
        HttpContext context,
        string code,
        string detail,
        IReadOnlyDictionary<string, string>? fields)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };

        if (fields is { Count: > 0 })
        {
            extensions["fields"] = fields;
        }

        return Results.Problem(
            title: code,
            detail: detail,
            statusCode: StatusCodes.Status409Conflict,
            instance: context.Request.Path,
            extensions: extensions);
    }

    private static decimal? RequestAmount(MoneyPayload? payload)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Amount)
            || !decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            return null;
        }

        return Amounts.RoundMoney(amount);
    }
}
