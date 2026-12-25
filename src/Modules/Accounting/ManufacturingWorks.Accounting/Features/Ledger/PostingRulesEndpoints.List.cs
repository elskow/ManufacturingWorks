using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class PostingRulesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, ClaimsPrincipal principal,
        HttpRequest request, Guid? legalEntityId, string? sourceEventType, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();
        var entity = AccountingRequest.RequireLegalEntityId(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.PostingRules
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity && x.IsActive);

        if (!string.IsNullOrWhiteSpace(sourceEventType))
        {
            query = query.Where(x => x.EventType == sourceEventType.Trim());
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = Paging.Meta(rows, hasMore, rule => rule.Id);

        var accountCodes = await AccountCodesAsync(database, tenantId, entity, rows, cancellationToken);

        return Results.Ok(new PageView<PostingRuleView>(rows.Select(rule => View(rule, accountCodes)).ToList(), page));
    }

}
