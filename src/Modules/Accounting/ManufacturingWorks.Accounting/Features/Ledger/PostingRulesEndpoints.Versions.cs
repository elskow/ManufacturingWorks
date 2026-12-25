using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class PostingRulesEndpoints
{
    internal static async Task<IResult> Versions(
        Guid postingRuleId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal, Guid? legalEntityId, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var rows = await database.PostingRules
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.RuleId == postingRuleId
                && (legalEntityId == null || x.LegalEntityId == legalEntityId))
            .OrderBy(x => x.Version)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No posting rule matches the identifier.");
        }

        await scopeAuthorizer.Demand(AccountingPermissions.Read, rows[0].LegalEntityId, cancellationToken);

        var accountCodes = await AccountCodesAsync(database, tenantId, rows[0].LegalEntityId, rows, cancellationToken);

        var views = rows.Select(rule => new PostingRuleHistoryVersionView(
            rule.Id,
            rule.RuleId,
            rule.Version,
            rule.LegalEntityId,
            rule.EventType,
            rule.DebitAccountId is { } debit ? accountCodes.GetValueOrDefault(debit, "") : "",
            rule.CreditAccountId is { } credit ? accountCodes.GetValueOrDefault(credit, "") : "",
            rule.ControlAccountId is { } control ? accountCodes.GetValueOrDefault(control, "") : null,
            rule.IsActive,
            rule.EffectiveFrom,
            rule.SupersededAt)).ToList();

        return Results.Ok(views);
    }
}
