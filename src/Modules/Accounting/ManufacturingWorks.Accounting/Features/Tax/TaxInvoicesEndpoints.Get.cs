using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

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
        var invoice = await database.TaxInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == taxInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, invoice.LegalEntityId, cancellationToken);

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
        var invoice = await database.TaxInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == taxInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, invoice.LegalEntityId, cancellationToken);

        var lines = await database.TaxInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.TaxInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);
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

        throw new Rejection(
            TaxInvoiceRejectionCodes.ExportFormatInvalid,
            "format must be json or csv.",
            new Dictionary<string, string> { ["format"] = "json or csv." });
    }
}
