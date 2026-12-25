using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record PostingRuleCreateRequest(
    Guid LegalEntityId, string? SourceEventType, string? DebitAccountCode,
    string? CreditAccountCode, string? ControlAccountCode);

internal sealed record PostingRuleVersionCreateRequest(
    string? DebitAccountCode, string? CreditAccountCode, string? ControlAccountCode);

internal static partial class PostingRulesEndpoints
{
    private static async Task<Account> ResolveAccountAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string? code,
        string field,
        CancellationToken cancellationToken)
    {
        var normalized = (code ?? "").Trim().ToUpperInvariant();

        if (normalized.Length is 0 or > 32)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} is required and may not exceed 32 characters.",
                field,
                "Required, at most 32 characters.");
        }

        var account = await database.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && x.Code == normalized,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_MISSING,
                $"No account matches {field} in the legal entity chart of accounts.",
                field,
                normalized);

        if (!account.IsActive)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_INACTIVE,
                $"Account {account.Code} is inactive.",
                field,
                account.Code);
        }

        return account;
    }

    private static async Task<Account?> ResolveControlAccountAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string? code,
        CancellationToken cancellationToken)
    {
        var normalized = (code ?? "").Trim().ToUpperInvariant();

        if (normalized.Length == 0)
        {
            return null;
        }

        if (normalized.Length > 32)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "controlAccountCode may not exceed 32 characters.",
                "controlAccountCode",
                "At most 32 characters.");
        }

        var account = await database.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && x.Code == normalized,
                cancellationToken);

        if (account is null || !account.IsActive || !account.IsControl)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING,
                "No active control account matches controlAccountCode in the legal entity chart of accounts.",
                "controlAccountCode",
                normalized);
        }

        return account;
    }

    private static Task<PostingRule?> LockActiveRuleByRuleIdAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid ruleId,
        CancellationToken cancellationToken) =>
        database.PostingRules
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.posting_rules
                WHERE tenant_id = {tenantId}
                  AND rule_id = {ruleId}
                  AND is_active
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

    private static Task<PostingRule?> LockActiveRuleAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string eventType,
        CancellationToken cancellationToken) =>
        database.PostingRules
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.posting_rules
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {legalEntityId}
                  AND event_type = {eventType}
                  AND is_active
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

    private static Task<Dictionary<Guid, string>> AccountCodesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<PostingRule> rules,
        CancellationToken cancellationToken)
    {
        var accountIds = rules
            .SelectMany(rule => new[] { rule.DebitAccountId, rule.CreditAccountId, rule.ControlAccountId })
            .OfType<Guid>()
            .Distinct()
            .ToList();

        return accountIds.Count == 0
            ? Task.FromResult(new Dictionary<Guid, string>())
            : database.Accounts
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && accountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);
    }

    private static PostingRuleView View(PostingRule rule, IReadOnlyDictionary<Guid, string> accountCodes) => new(
        rule.RuleId,
        rule.LegalEntityId,
        rule.EventType,
        rule.Version,
        rule.Id,
        rule.Version,
        rule.DebitAccountId is { } debit ? accountCodes.GetValueOrDefault(debit, "") : "",
        rule.CreditAccountId is { } credit ? accountCodes.GetValueOrDefault(credit, "") : "",
        rule.ControlAccountId is { } control ? accountCodes.GetValueOrDefault(control, "") : null,
        rule.EffectiveFrom);

    internal static IResult Events(ClaimsPrincipal principal)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);

        return Results.Ok(PostingEventCatalog.All
            .Select(entry => new PostingEventView(
                entry.EventType,
                entry.Module,
                entry.Label,
                entry.Description,
                entry.ExampleDocument))
            .ToList());
    }
}
