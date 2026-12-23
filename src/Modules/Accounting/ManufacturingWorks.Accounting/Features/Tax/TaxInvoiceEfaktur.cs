using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record EfakturPartyView(
    string Name,
    string? TaxIdentityType,
    string? TaxRegistrationNumber,
    string? TaxOfficeCode,
    string? Address,
    bool IsVatRegistered);

internal sealed record EfakturLineView(
    int LineNo,
    string? ItemCode,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    decimal UnitPrice,
    string TaxCode,
    decimal TaxRate,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record EfakturExportView(
    string Schema,
    string Boundary,
    string Status,
    string DocumentNumber,
    DateOnly IssueDate,
    string TransactionCode,
    string Currency,
    EfakturPartyView Seller,
    EfakturPartyView Buyer,
    IReadOnlyList<EfakturLineView> Lines);

internal static partial class TaxInvoicesEndpoints
{
    internal const string EfakturSchema = "manufacturingworks.efaktur.v1";
    internal const string EfakturBoundary = "export-only; map or import through the Indonesian e-Faktur/Coretax adapter; no automatic submission";

    internal static async Task<IResult> Efaktur(
        Guid taxInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        string? format,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var normalizedFormat = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();

        if (normalizedFormat is not ("json" or "csv"))
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.ExportFormatInvalid,
                "format must be json or csv.",
                new Dictionary<string, string> { ["format"] = "json or csv." });
        }

        var invoice = await database.TaxInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == taxInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, invoice.LegalEntityId, cancellationToken);

        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);

        if (!string.Equals(entity.CountryCode, "ID", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.EfakturSellerNotIndonesian,
                "e-Faktur/Coretax export is available only for Indonesian legal entities.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        if (!invoice.SellerIsVatRegistered)
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.SellerNotVatRegistered,
                "The seller is not VAT registered (PKP) and cannot export e-Faktur data.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        if (invoice.Status != TaxInvoiceStatuses.Issued)
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.StatusInvalid,
                "Only an issued tax invoice can be prepared for e-Faktur/Coretax export.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        var lines = await database.TaxInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.TaxInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);
        var itemIds = lines.Select(x => x.ItemId).Distinct().ToList();
        var items = itemIds.Count == 0
            ? []
            : await itemCatalog.GetMany(tenantId, itemIds, cancellationToken);
        var itemCodes = items.ToDictionary(x => x.ItemId, x => x.Code);
        var view = BuildEfakturView(invoice, lines, itemCodes);

        if (normalizedFormat == "json")
        {
            return Results.Ok(view);
        }

        var headers = new[]
        {
            "Schema",
            "DocumentNumber",
            "Status",
            "IssueDate",
            "TransactionCode",
            "Currency",
            "SellerName",
            "SellerTaxIdentityType",
            "SellerTaxRegistrationNumber",
            "SellerTaxOfficeCode",
            "SellerAddress",
            "SellerIsVatRegistered",
            "BuyerName",
            "BuyerTaxIdentityType",
            "BuyerTaxRegistrationNumber",
            "LineNo",
            "ItemCode",
            "ItemId",
            "Description",
            "Quantity",
            "Uom",
            "UnitPrice",
            "TaxCode",
            "TaxRate",
            "NetAmount",
            "TaxAmount",
            "GrossAmount",
        };
        var rows = view.Lines
            .Select(line => (IReadOnlyList<string?>)new[]
            {
                view.Schema,
                view.DocumentNumber,
                view.Status,
                view.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                view.TransactionCode,
                view.Currency,
                view.Seller.Name,
                view.Seller.TaxIdentityType ?? "",
                view.Seller.TaxRegistrationNumber ?? "",
                view.Seller.TaxOfficeCode ?? "",
                view.Seller.Address ?? "",
                view.Seller.IsVatRegistered ? "true" : "false",
                view.Buyer.Name,
                view.Buyer.TaxIdentityType ?? "",
                view.Buyer.TaxRegistrationNumber ?? "",
                line.LineNo.ToString(CultureInfo.InvariantCulture),
                line.ItemCode ?? "",
                line.ItemId.ToString(),
                line.Description ?? "",
                line.Quantity.ToString("0.######", CultureInfo.InvariantCulture),
                line.Uom,
                line.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture),
                line.TaxCode,
                line.TaxRate.ToString("0.########", CultureInfo.InvariantCulture),
                line.NetAmount.ToString("0.####", CultureInfo.InvariantCulture),
                line.TaxAmount.ToString("0.####", CultureInfo.InvariantCulture),
                line.GrossAmount.ToString("0.####", CultureInfo.InvariantCulture),
            })
            .ToList();
        var content = rows.Count == 0
            ? CsvFormat.Build(headers, [])
            : CsvFormat.Build(headers, rows);

        return Results.File(
            System.Text.Encoding.UTF8.GetBytes(content),
            CsvFormat.ContentType,
            $"efaktur-{invoice.Number}.csv");
    }

    internal static EfakturExportView BuildEfakturView(
        TaxInvoice invoice,
        IReadOnlyList<TaxInvoiceLine> lines,
        IReadOnlyDictionary<Guid, string> itemCodes) => new(
        EfakturSchema,
        EfakturBoundary,
        invoice.Status,
        invoice.Number,
        invoice.IssueDate,
        invoice.TransactionCode,
        invoice.Currency,
        new EfakturPartyView(
            invoice.SellerLegalEntityName,
            invoice.SellerTaxRegistrationType,
            invoice.SellerTaxRegistrationNumber,
            invoice.SellerTaxOfficeCode,
            invoice.SellerRegisteredAddress,
            invoice.SellerIsVatRegistered),
        new EfakturPartyView(
            invoice.BuyerName ?? "",
            invoice.BuyerTaxRegistrationType,
            invoice.BuyerTaxRegistrationNumber,
            null,
            null,
            false),
        lines
            .OrderBy(x => x.LineNo)
            .Select(line => new EfakturLineView(
                line.LineNo,
                itemCodes.TryGetValue(line.ItemId, out var code) ? code : null,
                line.ItemId,
                line.Description,
                line.Quantity,
                line.Uom,
                line.UnitPrice,
                line.TaxCode,
                line.TaxRate,
                line.NetAmount,
                line.TaxAmount,
                line.GrossAmount))
            .ToList());
}
