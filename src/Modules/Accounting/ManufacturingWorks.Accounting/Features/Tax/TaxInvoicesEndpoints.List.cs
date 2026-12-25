using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class TaxInvoicesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        Guid? customerInvoiceId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = AccountingRequest.JournalCursorValue(request);

        var entity = AccountingRequest.RequireLegalEntityId(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.TaxInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (customerId is { } customer && customer != Guid.Empty)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        if (customerInvoiceId is { } invoice && invoice != Guid.Empty)
        {
            query = query.Where(x => x.CustomerInvoiceId == invoice);
        }

        if (AccountingRequest.ValidateOptionalStatus(
                status,
                TaxInvoiceStatuses.All,
                "status is not a tax invoice status.",
                "issued, cancelled, or replaced.") is { } normalized)
        {
            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.IssuedAt > after.CreatedAt
                || (x.IssuedAt == after.CreatedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.IssuedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = AccountingRequest.JournalPageMeta(rows, hasMore, x => x.IssuedAt, x => x.Id);

        var lines = await LinesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(invoice => View(invoice, lines.GetValueOrDefault(invoice.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<TaxInvoiceView>(views, page));
    }
}
