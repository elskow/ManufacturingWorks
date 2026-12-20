using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ContractCreditExposure = ManufacturingWorks.Contracts.Accounting.CreditExposure;
using ContractCustomerInvoiceRequest = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest;
using ContractCustomerInvoiceResult = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceResult;
using ContractICreditExposureReader = ManufacturingWorks.Contracts.Accounting.ICreditExposureReader;
using ContractICustomerInvoicing = ManufacturingWorks.Contracts.Accounting.ICustomerInvoicing;

namespace ManufacturingWorks.Accounting;

internal static class CustomerInvoicePosting
{
    internal static async Task<PreparedCustomerInvoice> PrepareAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyList<CustomerInvoiceLineInput>? bodyLines,
        CancellationToken cancellationToken)
    {
        if (bodyLines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A customer invoice requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var taxCodes = await Subledger.TaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            bodyLines.Where(x => x is not null).Select(x => x.TaxCode),
            "output",
            cancellationToken);

        var lines = new List<PreparedCustomerInvoiceLine>(bodyLines.Count);
        var netTotal = 0m;
        var taxTotal = 0m;

        for (var index = 0; index < bodyLines.Count; index++)
        {
            var line = bodyLines[index] ?? throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A customer invoice line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            Format.EnsureIdentifier(line.ItemId, $"lines[{index}].itemId");

            if (line.Quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var quantity = Amounts.RoundQuantity(line.Quantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var uom = Subledger.RequiredText(line.Uom, $"lines[{index}].uom", 16);

            if (line.UnitPrice < 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                    "A line unit price carries a non-negative amount.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Non-negative." });
            }

            var unitPrice = Amounts.RoundMoney(line.UnitPrice);
            var code = (line.TaxCode ?? "").Trim().ToUpperInvariant();

            if (code.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_TAX_CODE_MISSING,
                    "A tax code is required on every invoice line.",
                    new Dictionary<string, string> { [$"lines[{index}].taxCode"] = "Required." });
            }

            var taxCode = taxCodes[code];

            var (net, tax, lineGross) = TaxCalculation.Compute(quantity, unitPrice, taxCode);

            netTotal += net;
            taxTotal += tax;

            lines.Add(new PreparedCustomerInvoiceLine(
                line.ItemId,
                Optional(line.Description, $"lines[{index}].description", 256),
                quantity,
                uom,
                unitPrice,
                net,
                taxCode.Code,
                taxCode.Rate,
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
                "A customer invoice requires a positive total.");
        }

        return new PreparedCustomerInvoice(lines, netTotal, taxTotal, gross);
    }

    internal static List<CustomerInvoiceLine> Lines(
        Guid invoiceId,
        Guid tenantId,
        PreparedCustomerInvoice prepared) =>
        prepared.Lines.Select((line, index) => new CustomerInvoiceLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CustomerInvoiceId = invoiceId,
            LineNo = index + 1,
            ItemId = line.ItemId,
            Description = line.Description,
            Quantity = line.Quantity,
            Uom = line.Uom,
            UnitPrice = line.UnitPrice,
            NetAmount = line.NetAmount,
            TaxCode = line.TaxCode,
            TaxRate = line.TaxRate,
            TaxAmount = line.TaxAmount,
            GrossAmount = line.GrossAmount,
        }).ToList();

    internal static async Task<CustomerInvoicePostingResult> PostLockedAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        CustomerInvoice invoice,
        IReadOnlyList<CustomerInvoiceLine> lines,
        Guid tenantId,
        Guid userId,
        string correlationId,
        string idempotencyKey,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        FxConversion? fx = null)
    {
        var taxRoutes = await TaxTransactions.ResolveRoutesAsync(
            database,
            tenantId,
            invoice.LegalEntityId,
            "output",
            lines.Select(x => x.TaxCode),
            cancellationToken);
        var roles = new List<string> { ControlRoles.Ar, ControlRoles.Revenue };

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            invoice.LegalEntityId,
            roles,
            cancellationToken);

        var journalLines = new List<JournalLineInput>(lines.Count * 2 + 1)
        {
            Subledger.Debit(
                accounts[ControlRoles.Ar],
                invoice.GrossAmount,
                $"{invoice.Number} {invoice.DeliveryNumber}"),
        };

        foreach (var line in lines)
        {
            if (line.NetAmount > 0m)
            {
                journalLines.Add(Subledger.Credit(
                    accounts[ControlRoles.Revenue],
                    line.NetAmount,
                    $"{invoice.Number} {line.Description ?? line.ItemId.ToString()}"));
            }

            if (line.TaxAmount > 0m)
            {
                var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];
                journalLines.Add(new JournalLineInput(
                    route.AccountId,
                    0m,
                    line.TaxAmount,
                    $"{invoice.Number} tax {line.TaxCode}"));
            }
        }

        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                invoice.LegalEntityId,
                invoice.InvoiceDate,
                invoice.Currency,
                $"Customer invoice {invoice.Number}",
                new JournalSource(
                    "Accounting",
                    SubledgerDocuments.CustomerInvoice,
                    invoice.Id,
                    SubledgerEvents.CustomerInvoicePosted,
                    invoice.DeliveryId),
                journalLines,
                idempotencyKey,
                userId,
                correlationId,
                now,
                Fx: fx),
            cancellationToken);

        var posted = invoice with
        {
            Status = SubledgerStatuses.Posted,
            OpenAmount = invoice.GrossAmount,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = userId,
            Version = invoice.Version + 1,
        };

        database.Entry(invoice).CurrentValues.SetValues(posted);

        TaxTransactions.AddRange(
            database,
            tenantId,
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
                    "output",
                    line.NetAmount,
                    line.TaxAmount,
                    line.Id,
                    line.LineNo,
                    SubledgerDocuments.CustomerInvoice,
                    invoice.Id,
                    invoice.Number,
                    route.AccountId,
                    route.TaxCode?.Jurisdiction ?? "",
                    route.TaxCode?.ReportCode ?? "");
            }).ToList(),
            now);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CustomerInvoicePosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = invoice.LegalEntityId,
                    customerInvoiceId = invoice.Id,
                    customerId = invoice.CustomerId,
                    deliveryId = invoice.DeliveryId,
                    deliveryNumber = invoice.DeliveryNumber,
                    documentNumber = invoice.Number,
                    outstandingAmount = invoice.GrossAmount,
                    currencyCode = invoice.Currency,
                    dueDate = invoice.DueDate,
                    paymentTermsCode = invoice.PaymentTermsCode,
                    taxRegistration = invoice.TaxRegistration,
                    occurredAt = now,
                },
                now,
                correlationId));

        return new CustomerInvoicePostingResult(posted, journal);
    }

    internal static async Task<Dictionary<Guid, List<CustomerInvoiceLine>>> LinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> invoiceIds,
        CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return [];
        }

        var identifiers = invoiceIds.ToList();
        var lines = await database.CustomerInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.CustomerInvoiceId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.CustomerInvoiceId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    internal static string? Optional(string? value, string field, int maxLength)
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
