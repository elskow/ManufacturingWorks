using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class JournalEntriesEndpoints
{
    internal static async Task<IResult> Get(
        Guid journalEntryId,
        AccountingDbContext database,
        IUserDirectory users,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);

        var entry = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == journalEntryId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No journal entry matches the identifier.");

        httpContext.SetVersionHeader(entry.Version);
        return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, entry, cancellationToken));
    }

}
