using System.Globalization;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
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
            throw new Rejection(RejectionCodes.ACCOUNTING_REASON_REQUIRED, "A reason of at most 512 characters is required.", "reason", "Required, at most 512 characters.");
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

        var lines = await database.TaxInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && taxInvoiceIds.Contains(x.TaxInvoiceId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.TaxInvoiceId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    internal static async Task<TaxInvoice> RequireReadableInvoiceAsync(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, Guid tenantId,
        Guid taxInvoiceId, CancellationToken cancellationToken)
    {
        var invoice = await database.TaxInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == taxInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, invoice.LegalEntityId, cancellationToken);
        return invoice;
    }

    internal static Task<List<TaxInvoiceLine>> InvoiceLinesAsync(
        AccountingDbContext database, Guid tenantId, Guid taxInvoiceId, CancellationToken cancellationToken) =>
        database.TaxInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.TaxInvoiceId == taxInvoiceId)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

    internal static async Task<Dictionary<Guid, string>> ItemCodesAsync(
        IItemCatalog itemCatalog, Guid tenantId, IReadOnlyList<TaxInvoiceLine> lines, CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
        {
            return [];
        }

        var itemIds = lines.Select(x => x.ItemId).Distinct().ToList();
        var items = await itemCatalog.GetMany(tenantId, itemIds, cancellationToken);
        return items.ToDictionary(x => x.ItemId, x => x.Code);
    }

    internal static async Task<TaxInvoiceView> ViewAsync(
        AccountingDbContext database, TaxInvoice invoice, CancellationToken cancellationToken) =>
        View(invoice, await InvoiceLinesAsync(database, invoice.TenantId, invoice.Id, cancellationToken));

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
        string correlationId) =>
        Subledger.Publish(
            database,
            invoice.TenantId,
            "TaxInvoiceIssued",
            eventId => new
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
            correlationId);

    internal static void AddCancelledOutbox(
        AccountingDbContext database,
        TaxInvoice invoice,
        DateTimeOffset now,
        string correlationId) =>
        Subledger.Publish(
            database,
            invoice.TenantId,
            "TaxInvoiceCancelled",
            eventId => new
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
            correlationId);

    internal static string BuildCsv(TaxInvoice invoice, IReadOnlyList<TaxInvoiceLine> lines)
    {
        var culture = CultureInfo.InvariantCulture;
        var builder = new StringBuilder();
        builder.Append('\uFEFF');
        AppendCsvRow(builder, [
            "DocumentNumber", "Status", "IssueDate", "TransactionCode", "Currency", "CustomerInvoiceNumber",
            "CustomerId", "BuyerName", "BuyerTaxRegistrationNumber", "BuyerTaxRegistrationType", "LegalEntityId",
            "SellerLegalEntityName", "SellerTaxRegistrationNumber", "SellerTaxRegistrationType",
            "SellerIsVatRegistered", "SellerTaxOfficeCode", "SellerRegisteredAddress", "ReplacesTaxInvoiceId",
            "ReplacedByTaxInvoiceId", "ReplacementReason", "CancellationReason", "CancelledAt", "ReplacedAt",
            "IssuedAt", "InvoiceNetAmount", "InvoiceTaxAmount", "InvoiceGrossAmount", "LineNo",
            "CustomerInvoiceLineId", "ItemId", "Description", "Quantity", "Uom", "UnitPrice", "TaxCode",
            "TaxRate", "LineNetAmount", "LineTaxAmount", "LineGrossAmount"]);

        var prefix = new[]
        {
            invoice.Number, invoice.Status, invoice.IssueDate.ToString("yyyy-MM-dd", culture),
            invoice.TransactionCode, invoice.Currency, invoice.CustomerInvoiceNumber,
            invoice.CustomerId.ToString(), invoice.BuyerName ?? "", invoice.BuyerTaxRegistrationNumber ?? "",
            invoice.BuyerTaxRegistrationType ?? "", invoice.LegalEntityId.ToString(),
            invoice.SellerLegalEntityName, invoice.SellerTaxRegistrationNumber ?? "",
            invoice.SellerTaxRegistrationType ?? "", invoice.SellerIsVatRegistered ? "true" : "false",
            invoice.SellerTaxOfficeCode ?? "", invoice.SellerRegisteredAddress ?? "",
            invoice.ReplacesTaxInvoiceId?.ToString() ?? "", invoice.ReplacedByTaxInvoiceId?.ToString() ?? "",
            invoice.ReplacementReason ?? "", invoice.CancellationReason ?? "",
            invoice.CancelledAt?.ToString("O", culture) ?? "", invoice.ReplacedAt?.ToString("O", culture) ?? "",
            invoice.IssuedAt.ToString("O", culture), Format.MoneyValue(invoice.NetAmount),
            Format.MoneyValue(invoice.TaxAmount), Format.MoneyValue(invoice.GrossAmount)
        };

        if (lines.Count == 0)
        {
            AppendCsvRow(builder, [.. prefix, .. new string[13]]);
            return builder.ToString();
        }

        foreach (var line in lines)
        {
            AppendCsvRow(builder, [
                .. prefix, line.LineNo.ToString(culture), line.CustomerInvoiceLineId.ToString(), line.ItemId.ToString(),
                line.Description ?? "", Format.QuantityValue(line.Quantity), line.Uom, Format.MoneyValue(line.UnitPrice),
                line.TaxCode, line.TaxRate.ToString("0.########", culture), Format.MoneyValue(line.NetAmount),
                Format.MoneyValue(line.TaxAmount), Format.MoneyValue(line.GrossAmount)]);
        }

        return builder.ToString();
    }

    private static void AppendCsvRow(StringBuilder builder, IEnumerable<string> values)
    {
        builder.AppendLine(string.Join(",", values.Select(CsvCell)));
    }

    internal static Task<IResult?> ReplayIssueAsync(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        string idempotencyKey,
        string requestFingerprint,
        Guid customerInvoiceId,
        HttpContext httpContext,
        bool requireExisting,
        CancellationToken cancellationToken) =>
        ReplayTaxInvoiceAsync(
            database, scopeAuthorizer, tenantId, idempotencyKey, SubledgerOperations.TaxInvoiceIssue, requestFingerprint,
            httpContext, requireExisting, invoice => invoice.CustomerInvoiceId == customerInvoiceId,
            "The Idempotency-Key was used to issue a tax invoice for another customer invoice.", cancellationToken);

    internal static Task<IResult?> ReplayReplaceAsync(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        string idempotencyKey,
        string requestFingerprint,
        Guid taxInvoiceId,
        HttpContext httpContext,
        bool requireExisting,
        CancellationToken cancellationToken) =>
        ReplayTaxInvoiceAsync(
            database, scopeAuthorizer, tenantId, idempotencyKey, SubledgerOperations.TaxInvoiceReplace, requestFingerprint,
            httpContext, requireExisting, invoice => invoice.ReplacesTaxInvoiceId == taxInvoiceId,
            "The Idempotency-Key was used to replace another tax invoice.", cancellationToken);

    private static async Task<IResult?> ReplayTaxInvoiceAsync(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        string idempotencyKey,
        string operation,
        string requestFingerprint,
        HttpContext httpContext,
        bool requireExisting,
        Func<TaxInvoice, bool> matches,
        string mismatchMessage,
        CancellationToken cancellationToken)
    {
        var idempotent = await Subledger.FindIdempotencyAsync(database, tenantId, idempotencyKey, operation, requestFingerprint, cancellationToken);

        if (idempotent is null)
        {
            return null;
        }

        var existing = await database.TaxInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == idempotent.DocumentId, cancellationToken);

        if (existing is null)
        {
            return requireExisting
                ? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the idempotency key.")
                : null;
        }

        if (!matches(existing))
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED, mismatchMessage, "Idempotency-Key", "Already used.");
        }

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);
        httpContext.SetVersionHeader(existing.Version);
        return Results.Ok(await ViewAsync(database, existing, cancellationToken));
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
