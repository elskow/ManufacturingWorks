using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerCreditNotesEndpoints
{
    internal static async Task<IResult> Get(
        Guid customerCreditNoteId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var note = await database.CustomerCreditNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == customerCreditNoteId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer credit note matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, note.LegalEntityId, cancellationToken);

        return Results.Ok(await ViewAsync(database, note, cancellationToken));
    }

}
