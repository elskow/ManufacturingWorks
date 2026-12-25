using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerCreditNotesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        Guid? correctsInvoiceId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var entity = AccountingRequest.RequireLegalEntityId(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.CustomerCreditNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (customerId is { } customer && customer != Guid.Empty)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        if (correctsInvoiceId is { } invoice && invoice != Guid.Empty)
        {
            query = query.Where(x => x.CorrectsInvoiceId == invoice);
        }

        var (rows, page) = await SubledgerQueries.PageByCreatedAtAsync(
            query,
            request,
            cancellationToken);

        var lines = await CustomerCreditNotePosting.LinesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(note => View(note, lines.GetValueOrDefault(note.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<CustomerCreditNoteView>(views, page));
    }

}
