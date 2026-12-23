using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class PostingRulesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? sourceEventType,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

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

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        var accountIds = rows
            .SelectMany(rule => new[] { rule.DebitAccountId, rule.CreditAccountId, rule.ControlAccountId })
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        var accountCodes = accountIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await database.Accounts
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == entity
                    && accountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);

        return Results.Ok(new PageView<PostingRuleView>(rows.Select(rule => View(rule, accountCodes)).ToList(), page));
    }

}
