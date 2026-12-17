using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class AccountsEndpoints
{
    internal static async Task<IResult> Get(
        Guid accountId,
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);

        var account = await database.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == accountId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No account matches the identifier.");

        httpContext.SetVersionHeader(account.Version);
        return Results.Ok(View(account));
    }

}
