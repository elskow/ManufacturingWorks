using ManufacturingWorks.Contracts;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class SupplierNoteKinds
{
    internal const string Credit = "credit";
    internal const string Debit = "debit";
}

internal sealed record SupplierNoteLineRequest(
    Guid? ItemId,
    decimal? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? TaxCode,
    string? AccountRole,
    string? Description);

internal sealed record SupplierNoteCreateRequest(
    Guid SupplierId,
    Guid LegalEntityId,
    Guid? CorrectsInvoiceId,
    string? Kind,
    DateOnly NoteDate,
    string? Currency,
    string? Reason,
    List<SupplierNoteLineRequest>? Lines);

internal sealed record SupplierNoteLineView(
    Guid Id,
    Guid? ItemId,
    string Description,
    decimal? Quantity,
    string? Uom,
    MoneyView? UnitPrice,
    string? TaxCode,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    string AccountRole);

internal sealed record SupplierNoteView(
    Guid Id,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid SupplierId,
    string Kind,
    Guid CorrectsInvoiceId,
    DateOnly NoteDate,
    string Currency,
    string Reason,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierNoteLineView> Lines);

internal sealed record PreparedSupplierNoteLine(
    Guid? ItemId,
    string Description,
    decimal Quantity,
    string? Uom,
    decimal UnitPrice,
    string TaxCode,
    decimal TaxRate,
    string AccountRole,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record PreparedSupplierNote(
    IReadOnlyList<PreparedSupplierNoteLine> Lines,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal static class SupplierNotes
{
    internal static string NormalizeKind(string? value)
    {
        var kind = (value ?? "").Trim().ToLowerInvariant();

        if (kind is not SupplierNoteKinds.Credit and not SupplierNoteKinds.Debit)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "kind must be credit or debit.",
                new Dictionary<string, string> { ["kind"] = "credit or debit." });
        }

        return kind;
    }

    internal static string DocumentType(string kind) =>
        kind == SupplierNoteKinds.Credit
            ? SubledgerDocuments.SupplierCreditNote
            : SubledgerDocuments.SupplierDebitNote;

    internal static string EventType(string kind) =>
        kind == SupplierNoteKinds.Credit
            ? SubledgerEvents.SupplierCreditNotePosted
            : SubledgerEvents.SupplierDebitNotePosted;

    internal static async Task<PreparedSupplierNote> PrepareLinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string currency,
        IReadOnlyList<SupplierNoteLineRequest>? requestLines,
        CancellationToken cancellationToken)
    {
        if (requestLines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier note requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var taxCodes = await Subledger.TaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            requestLines.Where(x => x is not null).Select(x => x.TaxCode),
            "input",
            cancellationToken);

        var prepared = new List<PreparedSupplierNoteLine>(requestLines.Count);
        var netTotal = 0m;
        var taxTotal = 0m;

        for (var index = 0; index < requestLines.Count; index++)
        {
            var line = requestLines[index] ?? throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier note line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            if (line.Quantity is not { } requestedQuantity || requestedQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A supplier note line requires a quantity greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var quantity = Amounts.RoundQuantity(requestedQuantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A supplier note line requires a quantity greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            if (line.UnitPrice is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A supplier note line requires a unit price.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Required." });
            }

            Subledger.EnsureAmountCurrency(line.UnitPrice, currency, $"lines[{index}].unitPrice");
            var unitPrice = AccountingFormat.ParseAmount(line.UnitPrice, $"lines[{index}].unitPrice");
            var code = (line.TaxCode ?? "").Trim().ToUpperInvariant();

            if (code.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_TAX_CODE_MISSING,
                    "A tax code is required on every supplier note line.",
                    new Dictionary<string, string> { [$"lines[{index}].taxCode"] = "Required." });
            }

            var taxCode = taxCodes[code];
            var (net, tax, gross) = TaxCalculation.Compute(quantity, unitPrice, taxCode);

            if (net <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                    "A supplier note line requires a positive net amount.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Positive net amount." });
            }

            netTotal += net;
            taxTotal += tax;

            prepared.Add(new PreparedSupplierNoteLine(
                line.ItemId is { } itemId && itemId != Guid.Empty ? itemId : null,
                Subledger.RequiredText(line.Description, $"lines[{index}].description", 256),
                quantity,
                OptionalText(line.Uom, $"lines[{index}].uom", 16),
                unitPrice,
                taxCode.Code,
                taxCode.Rate,
                NormalizeAccountRole(line.AccountRole, index),
                net,
                tax,
                gross));
        }

        netTotal = Amounts.RoundMoney(netTotal);
        taxTotal = Amounts.RoundMoney(taxTotal);
        var grossTotal = Amounts.RoundMoney(netTotal + taxTotal);

        if (grossTotal <= 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                "A supplier note requires a positive total.");
        }

        return new PreparedSupplierNote(prepared, netTotal, taxTotal, grossTotal);
    }

    internal static List<SupplierNoteLine> Lines(
        Guid noteId,
        Guid tenantId,
        PreparedSupplierNote prepared) =>
        prepared.Lines.Select((line, index) => new SupplierNoteLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SupplierNoteId = noteId,
            LineNo = index + 1,
            ItemId = line.ItemId,
            Description = line.Description,
            Quantity = line.Quantity,
            Uom = line.Uom,
            UnitPrice = line.UnitPrice,
            TaxCode = line.TaxCode,
            TaxRate = line.TaxRate,
            AccountRole = line.AccountRole,
            NetAmount = line.NetAmount,
            TaxAmount = line.TaxAmount,
            GrossAmount = line.GrossAmount,
        }).ToList();

    internal static async Task<Dictionary<Guid, List<SupplierNoteLine>>> LinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> noteIds,
        CancellationToken cancellationToken)
    {
        if (noteIds.Count == 0)
        {
            return [];
        }

        var identifiers = noteIds.ToList();
        var lines = await database.SupplierNoteLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.SupplierNoteId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.SupplierNoteId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    internal static async Task<SupplierNoteView> ViewAsync(
        AccountingDbContext database,
        SupplierNote note,
        CancellationToken cancellationToken)
    {
        var lines = await LinesAsync(database, note.TenantId, [note.Id], cancellationToken);
        return View(note, lines.GetValueOrDefault(note.Id) ?? []);
    }

    internal static SupplierNoteView View(
        SupplierNote note,
        IReadOnlyList<SupplierNoteLine> lines) => new(
        note.Id,
        note.Number,
        note.LegalEntityId,
        note.SupplierId,
        note.Kind,
        note.CorrectsInvoiceId,
        note.NoteDate,
        note.Currency,
        note.Reason,
        note.Status,
        Format.Money(note.NetAmount, note.Currency),
        Format.Money(note.TaxAmount, note.Currency),
        Format.Money(note.GrossAmount, note.Currency),
        note.JournalEntryId,
        note.PostedAt,
        note.Version,
        lines.Select(line => new SupplierNoteLineView(
            line.Id,
            line.ItemId,
            line.Description,
            line.Quantity,
            line.Uom,
            line.UnitPrice is { } unitPrice ? Format.Money(unitPrice, note.Currency) : null,
            line.TaxCode,
            Format.Money(line.NetAmount, note.Currency),
            Format.Money(line.TaxAmount, note.Currency),
            Format.Money(line.GrossAmount, note.Currency),
            line.AccountRole)).ToList());

    private static string NormalizeAccountRole(string? value, int index)
    {
        var role = string.IsNullOrWhiteSpace(value)
            ? ControlRoles.Expense
            : value.Trim().ToLowerInvariant();

        if (role is not ControlRoles.Expense and not ControlRoles.GrIr)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier note line account role must be expense or gr_ir.",
                new Dictionary<string, string> { [$"lines[{index}].accountRole"] = "expense or gr_ir." });
        }

        return role;
    }

    private static string? OptionalText(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();

        if (text.Length > maxLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }

        return text;
    }
}
