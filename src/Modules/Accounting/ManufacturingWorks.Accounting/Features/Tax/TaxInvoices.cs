using System.Text;
using ManufacturingWorks.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class TaxInvoiceStatuses
{
    internal const string Issued = "issued";
    internal const string Cancelled = "cancelled";
    internal const string Replaced = "replaced";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Issued,
        Cancelled,
        Replaced
    };
}

internal static partial class TaxInvoiceRejectionCodes
{
    internal const string InvoiceInvalid = "ACCOUNTING_TAX_INVOICE_INVOICE_INVALID";
    internal const string ActiveExists = "ACCOUNTING_TAX_INVOICE_ACTIVE_EXISTS";
    internal const string SellerNotVatRegistered = "ACCOUNTING_TAX_INVOICE_SELLER_NOT_VAT_REGISTERED";
    internal const string StatusInvalid = "ACCOUNTING_TAX_INVOICE_STATUS_INVALID";
    internal const string ExportFormatInvalid = "ACCOUNTING_TAX_INVOICE_EXPORT_FORMAT_INVALID";
    internal const string EfakturSellerNotIndonesian = "ACCOUNTING_EFAKTUR_SELLER_NOT_INDONESIAN";
}

internal sealed record TaxInvoiceIssueRequest(string? TransactionCode, DateOnly? IssueDate);

internal sealed record TaxInvoiceCancelRequest(string? Reason);

internal sealed record TaxInvoiceReplaceRequest(string? Reason, string? TransactionCode, DateOnly? IssueDate);

internal sealed record TaxInvoiceLineView(
    Guid Id,
    Guid CustomerInvoiceLineId,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    MoneyView UnitPrice,
    string TaxCode,
    decimal TaxRate,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount);

internal sealed record TaxInvoiceView(
    Guid Id,
    string DocumentNumber,
    string Status,
    Guid LegalEntityId,
    Guid CustomerInvoiceId,
    string CustomerInvoiceNumber,
    Guid CustomerId,
    DateOnly IssueDate,
    string TransactionCode,
    string Currency,
    string SellerLegalEntityName,
    string? SellerTaxRegistrationNumber,
    string? SellerTaxRegistrationType,
    bool SellerIsVatRegistered,
    string? SellerTaxOfficeCode,
    string? SellerRegisteredAddress,
    string? BuyerName,
    string? BuyerTaxRegistrationNumber,
    string? BuyerTaxRegistrationType,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    Guid? ReplacesTaxInvoiceId,
    Guid? ReplacedByTaxInvoiceId,
    string? ReplacementReason,
    string? CancellationReason,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? ReplacedAt,
    DateTimeOffset IssuedAt,
    Guid IssuedByUserId,
    int Version,
    IReadOnlyList<TaxInvoiceLineView> Lines);

internal static partial class TaxInvoicesEndpoints
{
    internal static string RequireReason(string? value)
    {
        var reason = (value ?? "").Trim();

        if (reason.Length is 0 or > 512)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_REASON_REQUIRED,
                "A reason of at most 512 characters is required.",
                new Dictionary<string, string> { ["reason"] = "Required, at most 512 characters." });
        }

        return reason;
    }

    internal static async Task<Dictionary<Guid, List<TaxInvoiceLine>>> LinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> taxInvoiceIds,
        CancellationToken cancellationToken)
    {
        if (taxInvoiceIds.Count == 0)
        {
            return [];
        }

        var identifiers = taxInvoiceIds.ToList();
        var lines = await database.TaxInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.TaxInvoiceId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.TaxInvoiceId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    internal static async Task<TaxInvoiceView> ViewAsync(
        AccountingDbContext database,
        TaxInvoice invoice,
        CancellationToken cancellationToken)
    {
        var lines = await LinesAsync(database, invoice.TenantId, [invoice.Id], cancellationToken);
        return View(invoice, lines.GetValueOrDefault(invoice.Id) ?? []);
    }

    internal static TaxInvoiceView View(
        TaxInvoice invoice,
        IReadOnlyList<TaxInvoiceLine> lines) => new(
        invoice.Id,
        invoice.Number,
        invoice.Status,
        invoice.LegalEntityId,
        invoice.CustomerInvoiceId,
        invoice.CustomerInvoiceNumber,
        invoice.CustomerId,
        invoice.IssueDate,
        invoice.TransactionCode,
        invoice.Currency,
        invoice.SellerLegalEntityName,
        invoice.SellerTaxRegistrationNumber,
        invoice.SellerTaxRegistrationType,
        invoice.SellerIsVatRegistered,
        invoice.SellerTaxOfficeCode,
        invoice.SellerRegisteredAddress,
        invoice.BuyerName,
        invoice.BuyerTaxRegistrationNumber,
        invoice.BuyerTaxRegistrationType,
        Format.Money(invoice.NetAmount, invoice.Currency),
        Format.Money(invoice.TaxAmount, invoice.Currency),
        Format.Money(invoice.GrossAmount, invoice.Currency),
        invoice.ReplacesTaxInvoiceId,
        invoice.ReplacedByTaxInvoiceId,
        invoice.ReplacementReason,
        invoice.CancellationReason,
        invoice.CancelledAt,
        invoice.ReplacedAt,
        invoice.IssuedAt,
        invoice.IssuedByUserId,
        invoice.Version,
        lines.Select(line => new TaxInvoiceLineView(
            line.Id,
            line.CustomerInvoiceLineId,
            line.ItemId,
            line.Description,
            line.Quantity,
            line.Uom,
            Format.Money(line.UnitPrice, invoice.Currency),
            line.TaxCode,
            line.TaxRate,
            Format.Money(line.NetAmount, invoice.Currency),
            Format.Money(line.TaxAmount, invoice.Currency),
            Format.Money(line.GrossAmount, invoice.Currency))).ToList());

    internal static void AddIssuedOutbox(
        AccountingDbContext database,
        TaxInvoice invoice,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                invoice.TenantId,
                eventId,
                "TaxInvoiceIssued",
                new
                {
                    eventId,
                    tenantId = invoice.TenantId,
                    legalEntityId = invoice.LegalEntityId,
                    taxInvoiceId = invoice.Id,
                    documentNumber = invoice.Number,
                    customerInvoiceId = invoice.CustomerInvoiceId,
                    customerInvoiceNumber = invoice.CustomerInvoiceNumber,
                    customerId = invoice.CustomerId,
                    issueDate = invoice.IssueDate,
                    transactionCode = invoice.TransactionCode,
                    status = invoice.Status,
                    currencyCode = invoice.Currency,
                    netAmount = invoice.NetAmount,
                    taxAmount = invoice.TaxAmount,
                    grossAmount = invoice.GrossAmount,
                    replacesTaxInvoiceId = invoice.ReplacesTaxInvoiceId,
                    issuedAt = invoice.IssuedAt,
                    occurredAt = now
                },
                now,
                correlationId));
    }

    internal static void AddCancelledOutbox(
        AccountingDbContext database,
        TaxInvoice invoice,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                invoice.TenantId,
                eventId,
                "TaxInvoiceCancelled",
                new
                {
                    eventId,
                    tenantId = invoice.TenantId,
                    legalEntityId = invoice.LegalEntityId,
                    taxInvoiceId = invoice.Id,
                    documentNumber = invoice.Number,
                    customerInvoiceId = invoice.CustomerInvoiceId,
                    customerInvoiceNumber = invoice.CustomerInvoiceNumber,
                    customerId = invoice.CustomerId,
                    issueDate = invoice.IssueDate,
                    transactionCode = invoice.TransactionCode,
                    status = invoice.Status,
                    cancellationReason = invoice.CancellationReason,
                    cancelledAt = invoice.CancelledAt,
                    occurredAt = now
                },
                now,
                correlationId));
    }

    internal static string BuildCsv(TaxInvoice invoice, IReadOnlyList<TaxInvoiceLine> lines)
    {
        var builder = new StringBuilder();
        builder.Append('\uFEFF');
        AppendCsvRow(
            builder,
            [
                "DocumentNumber",
                "Status",
                "IssueDate",
                "TransactionCode",
                "Currency",
                "CustomerInvoiceNumber",
                "CustomerId",
                "BuyerName",
                "BuyerTaxRegistrationNumber",
                "BuyerTaxRegistrationType",
                "LegalEntityId",
                "SellerLegalEntityName",
                "SellerTaxRegistrationNumber",
                "SellerTaxRegistrationType",
                "SellerIsVatRegistered",
                "SellerTaxOfficeCode",
                "SellerRegisteredAddress",
                "ReplacesTaxInvoiceId",
                "ReplacedByTaxInvoiceId",
                "ReplacementReason",
                "CancellationReason",
                "CancelledAt",
                "ReplacedAt",
                "IssuedAt",
                "InvoiceNetAmount",
                "InvoiceTaxAmount",
                "InvoiceGrossAmount",
                "LineNo",
                "CustomerInvoiceLineId",
                "ItemId",
                "Description",
                "Quantity",
                "Uom",
                "UnitPrice",
                "TaxCode",
                "TaxRate",
                "LineNetAmount",
                "LineTaxAmount",
                "LineGrossAmount"
            ]);

        var prefix = new[]
        {
            invoice.Number,
            invoice.Status,
            invoice.IssueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            invoice.TransactionCode,
            invoice.Currency,
            invoice.CustomerInvoiceNumber,
            invoice.CustomerId.ToString(),
            invoice.BuyerName ?? "",
            invoice.BuyerTaxRegistrationNumber ?? "",
            invoice.BuyerTaxRegistrationType ?? "",
            invoice.LegalEntityId.ToString(),
            invoice.SellerLegalEntityName,
            invoice.SellerTaxRegistrationNumber ?? "",
            invoice.SellerTaxRegistrationType ?? "",
            invoice.SellerIsVatRegistered ? "true" : "false",
            invoice.SellerTaxOfficeCode ?? "",
            invoice.SellerRegisteredAddress ?? "",
            invoice.ReplacesTaxInvoiceId?.ToString() ?? "",
            invoice.ReplacedByTaxInvoiceId?.ToString() ?? "",
            invoice.ReplacementReason ?? "",
            invoice.CancellationReason ?? "",
            invoice.CancelledAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            invoice.ReplacedAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            invoice.IssuedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            Format.MoneyValue(invoice.NetAmount),
            Format.MoneyValue(invoice.TaxAmount),
            Format.MoneyValue(invoice.GrossAmount)
        };

        if (lines.Count == 0)
        {
            var emptyLine = new[] { "", "", "", "", "", "", "", "", "", "", "", "", "" };
            AppendCsvRow(builder, [.. prefix, .. emptyLine]);
            return builder.ToString();
        }

        foreach (var line in lines)
        {
            AppendCsvRow(
                builder,
                [
                    .. prefix,
                    line.LineNo.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    line.CustomerInvoiceLineId.ToString(),
                    line.ItemId.ToString(),
                    line.Description ?? "",
                    Format.QuantityValue(line.Quantity),
                    line.Uom,
                    Format.MoneyValue(line.UnitPrice),
                    line.TaxCode,
                    line.TaxRate.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture),
                    Format.MoneyValue(line.NetAmount),
                    Format.MoneyValue(line.TaxAmount),
                    Format.MoneyValue(line.GrossAmount)
                ]);
        }

        return builder.ToString();
    }

    private static void AppendCsvRow(StringBuilder builder, IEnumerable<string> values)
    {
        builder.AppendLine(string.Join(",", values.Select(CsvCell)));
    }

    private static string CsvCell(string? value)
    {
        var safe = value ?? "";

        if (safe.Length > 0 && safe[0] is '=' or '+' or '@' or '\t' or '\r')
        {
            safe = "'" + safe;
        }

        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
