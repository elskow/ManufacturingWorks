using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class PostingRulesEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail, ClaimsPrincipal principal, HttpContext httpContext,
        PostingRuleCreateRequest body, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var legalEntityId = AccountingRequest.RequireLegalEntityId(body.LegalEntityId);
        await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, legalEntityId, cancellationToken);

        await Subledger.RequireActiveEntityAsync(legalEntities, legalEntityId, cancellationToken);

        var eventType = (body.SourceEventType ?? "").Trim();

        if (eventType.Length is 0 or > 64)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "sourceEventType is required and may not exceed 64 characters.",
                "sourceEventType",
                "Required, at most 64 characters.");
        }

        if (!PostingEventCatalog.Contains(eventType))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "sourceEventType is not a registered posting event.",
                "sourceEventType",
                "Choose a registered posting event.");
        }

        var debit = await ResolveAccountAsync(
            database,
            tenantId,
            legalEntityId,
            body.DebitAccountCode,
            "debitAccountCode",
            cancellationToken);
        var credit = await ResolveAccountAsync(
            database,
            tenantId,
            legalEntityId,
            body.CreditAccountCode,
            "creditAccountCode",
            cancellationToken);
        var control = await ResolveControlAccountAsync(
            database,
            tenantId,
            legalEntityId,
            body.ControlAccountCode,
            cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var active = await LockActiveRuleAsync(
            database,
            tenantId,
            legalEntityId,
            eventType,
            cancellationToken);

        var ruleId = active?.RuleId ?? Guid.NewGuid();
        var version = (active?.Version ?? 0) + 1;

        if (active is not null)
        {
            database.Entry(active).CurrentValues.SetValues(active with
            {
                IsActive = false,
                SupersededAt = now
            });
        }

        var rule = new PostingRule
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RuleId = ruleId,
            Version = version,
            LegalEntityId = legalEntityId,
            EventType = eventType,
            DebitAccountId = debit.Id,
            CreditAccountId = credit.Id,
            ControlAccountId = control?.Id,
            EffectiveFrom = now,
            IsActive = true
        };

        database.PostingRules.Add(rule);

        try
        {
            await Subledger.SaveAndCommitAsync(database, transaction, cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_RULE_VERSION_CONFLICT,
                "Another rule version for the legal entity and event type was activated concurrently.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.postingrule.create",
                "PostingRule",
                rule.RuleId,
                rule.LegalEntityId,
                null,
                new
                {
                    rule.RuleId,
                    rule.Version,
                    rule.EventType,
                    debitAccountCode = debit.Code,
                    creditAccountCode = credit.Code,
                    controlAccountCode = control?.Code
                }),
            cancellationToken);

        httpContext.SetVersionHeader(rule.Version);
        return Results.Created(
            $"/api/v1/posting-rules/{rule.RuleId}",
            new PostingRuleView(
                rule.RuleId,
                rule.LegalEntityId,
                rule.EventType,
                rule.Version,
                rule.Id,
                rule.Version,
                debit.Code,
                credit.Code,
                control?.Code,
                rule.EffectiveFrom));
    }

}
