using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Accounting;

internal static partial class TaxInvoicesEndpoints
{
    internal static async Task<IResult> Get(
        Guid taxInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var invoice = await RequireReadableInvoiceAsync(database, scopeAuthorizer, tenantId, taxInvoiceId, cancellationToken);

        return Results.Ok(await ViewAsync(database, invoice, cancellationToken));
    }

    internal static async Task<IResult> Export(
        Guid taxInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        string? format,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var invoice = await RequireReadableInvoiceAsync(database, scopeAuthorizer, tenantId, taxInvoiceId, cancellationToken);
        var lines = await InvoiceLinesAsync(database, tenantId, invoice.Id, cancellationToken);
        var normalized = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();

        if (normalized == "json")
        {
            return Results.Ok(View(invoice, lines));
        }

        if (normalized == "csv")
        {
            var content = BuildCsv(invoice, lines);
            return Results.File(
                Encoding.UTF8.GetBytes(content),
                "text/csv; charset=utf-8",
                $"tax-invoice-{invoice.Number}.csv");
        }

        throw new Rejection(TaxInvoiceRejectionCodes.ExportFormatInvalid, "format must be json or csv.", "format", "json or csv.");
    }
}
