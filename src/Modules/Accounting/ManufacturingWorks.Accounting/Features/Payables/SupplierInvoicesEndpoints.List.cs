using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierInvoicesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? supplierId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var entity = AccountingRequest.RequireLegalEntityId(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (supplierId is { } supplier && supplier != Guid.Empty)
        {
            query = query.Where(x => x.SupplierId == supplier);
        }

        if (AccountingRequest.ValidateOptionalStatus(
            status,
            SubledgerStatuses.Invoice,
            "status is not a supplier invoice status.",
            "draft, posted, partially_paid, or paid.") is { } normalized)
        {
            query = query.Where(x => x.Status == normalized);
        }

        var (rows, page) = await SubledgerQueries.PageByCreatedAtAsync(
            query,
            request,
            cancellationToken);

        var lines = await LinesAsync(database, tenantId, rows.Select(x => x.Id).ToList(), cancellationToken);
        var views = rows
            .Select(invoice => View(invoice, lines.GetValueOrDefault(invoice.Id) ?? [], false))
            .ToList();

        return Results.Ok(new PageView<SupplierInvoiceView>(views, page));
    }
}
