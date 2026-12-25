using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerReceiptsEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var entity = AccountingRequest.RequireLegalEntityId(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.CustomerReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (customerId is { } customer && customer != Guid.Empty)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        var (rows, page) = await SubledgerQueries.PageByCreatedAtAsync(
            query,
            request,
            cancellationToken);

        var allocations = await AllocationsAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(receipt => View(receipt, allocations.GetValueOrDefault(receipt.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<CustomerReceiptView>(views, page));
    }

}
