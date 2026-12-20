using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class CustomerCreditNotePosting
{
    internal static async Task<PreparedCustomerCreditNote> PrepareAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string currency,
        IReadOnlyList<CustomerCreditNoteLineRequest>? requestLines,
        CancellationToken cancellationToken)
    {
        if (requestLines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A customer credit note requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var taxCodes = await Subledger.TaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            requestLines.Where(x => x is not null).Select(x => x.TaxCode),
            "output",
            cancellationToken);

        var prepared = new List<PreparedCustomerCreditNoteLine>(requestLines.Count);
        var netTotal = 0m;
        var taxTotal = 0m;

        for (var index = 0; index < requestLines.Count; index++)
        {
            var line = requestLines[index] ?? throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A customer credit note line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            if (line.Quantity is not { } quantity || quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A credit note line requires a quantity greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            quantity = Amounts.RoundQuantity(quantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A credit note line requires a quantity greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            if (line.UnitPrice is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A credit note line requires a unit price.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Required." });
            }

            Subledger.EnsureAmountCurrency(line.UnitPrice, currency, $"lines[{index}].unitPrice");

            var unitPrice = AccountingFormat.ParseAmount(line.UnitPrice, $"lines[{index}].unitPrice");
            var code = (line.TaxCode ?? "").Trim().ToUpperInvariant();

            if (code.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_TAX_CODE_MISSING,
                    "A tax code is required on every credit note line.",
                    new Dictionary<string, string> { [$"lines[{index}].taxCode"] = "Required." });
            }

            var taxCode = taxCodes[code];
            var (net, tax, lineGross) = TaxCalculation.Compute(quantity, unitPrice, taxCode);

            if (net <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                    "A credit note line requires a positive net amount.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Positive net amount." });
            }

            netTotal += net;
            taxTotal += tax;

            prepared.Add(new PreparedCustomerCreditNoteLine(
                NormalizeItemId(line.ItemId),
                Subledger.RequiredText(line.Description, $"lines[{index}].description", 256),
                quantity,
                OptionalText(line.Uom, $"lines[{index}].uom", 16),
                unitPrice,
                taxCode.Code,
                taxCode.Rate,
                net,
                tax,
                lineGross));
        }

        netTotal = Amounts.RoundMoney(netTotal);
        taxTotal = Amounts.RoundMoney(taxTotal);
        var gross = Amounts.RoundMoney(netTotal + taxTotal);

        if (gross <= 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                "A customer credit note requires a positive total.");
        }

        return new PreparedCustomerCreditNote(prepared, netTotal, taxTotal, gross);
    }

    internal static List<CustomerCreditNoteLine> Lines(
        Guid creditNoteId,
        Guid tenantId,
        PreparedCustomerCreditNote prepared) =>
        prepared.Lines.Select((line, index) => new CustomerCreditNoteLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CreditNoteId = creditNoteId,
            LineNo = index + 1,
            ItemId = line.ItemId,
            Description = line.Description,
            Quantity = line.Quantity,
            Uom = line.Uom,
            UnitPrice = line.UnitPrice,
            TaxCode = line.TaxCode,
            NetAmount = line.NetAmount,
            TaxAmount = line.TaxAmount,
            GrossAmount = line.GrossAmount,
        }).ToList();

    internal static async Task<JournalPosting> PostJournalAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        Guid tenantId,
        Guid legalEntityId,
        Guid creditNoteId,
        string number,
        string invoiceNumber,
        DateOnly creditDate,
        string currency,
        PreparedCustomerCreditNote prepared,
        IReadOnlyDictionary<string, TaxAccountRoute> taxRoutes,
        Guid userId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        FxConversion? fx = null)
    {
        var roles = new List<string> { ControlRoles.Ar, ControlRoles.Revenue };

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            legalEntityId,
            roles,
            cancellationToken);

        var journalLines = new List<JournalLineInput>(3)
        {
            Subledger.Debit(
                accounts[ControlRoles.Revenue],
                prepared.NetAmount,
                $"{number} revenue reversal {invoiceNumber}"),
        };

        foreach (var line in prepared.Lines.Where(x => x.TaxAmount > 0m))
        {
            var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];
            journalLines.Add(new JournalLineInput(
                route.AccountId,
                line.TaxAmount,
                0m,
                $"{number} output tax reversal {line.TaxCode}"));
        }

        journalLines.Add(Subledger.Credit(
            accounts[ControlRoles.Ar],
            prepared.GrossAmount,
            $"{number} {invoiceNumber}"));

        return await JournalWriter.CreateAsync(
            database,
            numbering,
            tenantId,
            legalEntityId,
            creditDate,
            currency,
            $"Customer credit note {number}",
            new JournalSource(
                "Accounting",
                SubledgerDocuments.CustomerCreditNote,
                creditNoteId,
                SubledgerEvents.CustomerCreditNotePosted),
            journalLines,
            $"accounting:customer_credit_note:{creditNoteId}",
            userId,
            correlationId,
            now,
            cancellationToken,
            fx);
    }

    internal static async Task<Dictionary<Guid, List<CustomerCreditNoteLine>>> LinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> creditNoteIds,
        CancellationToken cancellationToken)
    {
        if (creditNoteIds.Count == 0)
        {
            return [];
        }

        var identifiers = creditNoteIds.ToList();
        var lines = await database.CustomerCreditNoteLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.CreditNoteId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.CreditNoteId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    internal static Guid? NormalizeItemId(Guid? itemId) =>
        itemId is { } value && value != Guid.Empty ? value : null;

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
