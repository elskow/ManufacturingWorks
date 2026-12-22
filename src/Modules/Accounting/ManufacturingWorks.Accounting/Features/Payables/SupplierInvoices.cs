using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Accounting;

internal sealed record SupplierInvoiceLineRequest(
    Guid ItemId,
    decimal? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? TaxCode,
    string? AccountRole,
    string? Description);

internal sealed record SupplierInvoiceCreateRequest(
    Guid SupplierId,
    string? SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    Guid? MatchReferenceId,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string? Currency,
    string? OverrideReason,
    Guid? CorrectsInvoiceId,
    List<SupplierInvoiceLineRequest>? Lines);

internal sealed record SupplierInvoiceLineView(
    Guid Id,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    MoneyView UnitPrice,
    string TaxCode,
    decimal TaxRate,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    string AccountRole);

internal sealed record SupplierInvoiceView(
    Guid Id,
    string DocumentNumber,
    Guid SupplierId,
    string SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    Guid? MatchReferenceId,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string Currency,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    MoneyView OutstandingAmount,
    Guid? CorrectsInvoiceId,
    bool Duplicate,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierInvoiceLineView> Lines);

internal static partial class SupplierInvoicesEndpoints
{
    private static async Task<PreparedSupplierInvoice> PrepareLinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string currency,
        List<SupplierInvoiceLineRequest>? bodyLines,
        bool linkedToProcurement,
        CancellationToken cancellationToken)
    {
        if (bodyLines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier invoice requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var taxCodes = await Subledger.TaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            bodyLines.Where(x => x is not null).Select(x => x.TaxCode),
            "input",
            cancellationToken);

        var lines = new List<PreparedSupplierLine>(bodyLines.Count);
        var netTotal = 0m;
        var taxTotal = 0m;

        for (var index = 0; index < bodyLines.Count; index++)
        {
            var line = bodyLines[index] ?? throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier invoice line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            Format.EnsureIdentifier(line.ItemId, $"lines[{index}].itemId");

            if (line.Quantity is not { } requestedQuantity || requestedQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var quantity = Amounts.RoundQuantity(requestedQuantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var uom = Subledger.RequiredText(line.Uom, $"lines[{index}].uom", 16);
            var unitPrice = AccountingFormat.ParseAmount(line.UnitPrice, $"lines[{index}].unitPrice");
            Subledger.EnsureAmountCurrency(line.UnitPrice, currency, $"lines[{index}].unitPrice");
            var taxCode = taxCodes[NormalizeTaxCode(line.TaxCode)];

            var (net, tax, grossLine) = TaxCalculation.Compute(quantity, unitPrice, taxCode);
            var role = NormalizeAccountRole(line.AccountRole, index, linkedToProcurement);

            netTotal += net;
            taxTotal += tax;

            lines.Add(new PreparedSupplierLine(
                line.ItemId,
                NormalizeOptional(line.Description, $"lines[{index}].description", 256),
                quantity,
                uom,
                unitPrice,
                net,
                taxCode.Code,
                taxCode.Rate,
                tax,
                grossLine,
                role));
        }

        netTotal = Amounts.RoundMoney(netTotal);
        taxTotal = Amounts.RoundMoney(taxTotal);
        var gross = Amounts.RoundMoney(netTotal + taxTotal);

        if (gross <= 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                "A supplier invoice requires a positive total.");
        }

        return new PreparedSupplierInvoice(lines, netTotal, taxTotal, gross);
    }

    private static string NormalizeTaxCode(string? value)
    {
        var code = (value ?? "").Trim().ToUpperInvariant();

        if (code.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_TAX_CODE_MISSING,
                "A tax code is required on every invoice line.",
                new Dictionary<string, string> { ["taxCode"] = "Required." });
        }

        return code;
    }

    private static string NormalizeAccountRole(string? value, int index, bool linkedToProcurement)
    {
        var role = string.IsNullOrWhiteSpace(value)
            ? linkedToProcurement ? ControlRoles.GrIr : ControlRoles.Expense
            : value.Trim().ToLowerInvariant();

        if (role is not ControlRoles.Expense and not ControlRoles.GrIr)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier invoice line account role must be expense or gr_ir.",
                new Dictionary<string, string> { [$"lines[{index}].accountRole"] = "expense or gr_ir." });
        }

        return role;
    }

    private static string EffectiveAccountRole(string? value, SupplierInvoice invoice) =>
        !string.IsNullOrWhiteSpace(value)
            ? value.Trim().ToLowerInvariant()
            : invoice.PurchaseOrderId is not null || invoice.GoodsReceiptId is not null
                ? ControlRoles.GrIr
                : ControlRoles.Expense;

    private static string? NormalizeOptional(string? value, string field, int maxLength)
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

    private static async Task<SupplierInvoiceView> ViewAsync(
        AccountingDbContext database,
        SupplierInvoice invoice,
        bool duplicate,
        CancellationToken cancellationToken)
    {
        var lines = await LinesAsync(database, invoice.TenantId, [invoice.Id], cancellationToken);
        return View(invoice, lines.GetValueOrDefault(invoice.Id) ?? [], duplicate);
    }

    private static async Task<Dictionary<Guid, List<SupplierInvoiceLine>>> LinesAsync(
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
        var lines = await database.SupplierInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.SupplierInvoiceId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.SupplierInvoiceId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static SupplierInvoiceView View(
        SupplierInvoice invoice,
        IReadOnlyList<SupplierInvoiceLine> lines,
        bool duplicate) => new(
        invoice.Id,
        invoice.Number,
        invoice.SupplierId,
        invoice.SupplierInvoiceNumber,
        invoice.LegalEntityId,
        invoice.PurchaseOrderId,
        invoice.GoodsReceiptId,
        invoice.MatchReferenceId,
        invoice.InvoiceDate,
        invoice.DueDate,
        invoice.PaymentTermsCode,
        invoice.Currency,
        invoice.Status,
        Format.Money(invoice.NetAmount, invoice.Currency),
        Format.Money(invoice.TaxAmount, invoice.Currency),
        Format.Money(invoice.GrossAmount, invoice.Currency),
        Format.Money(invoice.OpenAmount, invoice.Currency),
        invoice.CorrectsInvoiceId,
        duplicate,
        invoice.JournalEntryId,
        invoice.PostedAt,
        invoice.Version,
        lines.Select(line => new SupplierInvoiceLineView(
            line.Id,
            line.ItemId,
            line.Description,
            line.Quantity,
            line.Uom,
            Format.Money(line.UnitPrice, invoice.Currency),
            line.TaxCode,
            line.TaxRate,
            Format.Money(line.NetAmount, invoice.Currency),
            Format.Money(line.TaxAmount, invoice.Currency),
            Format.Money(line.GrossAmount, invoice.Currency),
            EffectiveAccountRole(line.AccountRole, invoice))).ToList());

    private sealed record PreparedSupplierInvoice(
        IReadOnlyList<PreparedSupplierLine> Lines,
        decimal NetAmount,
        decimal TaxAmount,
        decimal GrossAmount);

    private sealed record PreparedSupplierLine(
        Guid ItemId,
        string? Description,
        decimal Quantity,
        string Uom,
        decimal UnitPrice,
        decimal NetAmount,
        string TaxCode,
        decimal TaxRate,
        decimal TaxAmount,
        decimal GrossAmount,
        string AccountRole);
}
