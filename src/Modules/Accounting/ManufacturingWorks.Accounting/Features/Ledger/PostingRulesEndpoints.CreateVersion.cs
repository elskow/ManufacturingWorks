using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class PostingRulesEndpoints
{
    internal static async Task<IResult> CreateVersion(
        Guid postingRuleId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        PostingRuleVersionCreateRequest body,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var active = await LockActiveRuleByRuleIdAsync(database, tenantId, postingRuleId, cancellationToken);

        if (active is null)
        {
            var exists = await database.PostingRules
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.RuleId == postingRuleId, cancellationToken);

            throw exists
                ? new Rejection(
                    RejectionCodes.ACCOUNTING_POSTING_RULE_SUPERSEDED,
                    "The posting rule has no active version to supersede.")
                : new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No posting rule matches the identifier.");
        }

        await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, active.LegalEntityId, cancellationToken);

        if (legalEntityId is { } requestedEntity && requestedEntity != active.LegalEntityId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No posting rule matches the identifier.");
        }

        request.RequireVersion(active.Version);

        var entity = await legalEntities.Get(active.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var debit = await ResolveAccountAsync(
            database,
            tenantId,
            active.LegalEntityId,
            body.DebitAccountCode,
            "debitAccountCode",
            cancellationToken);
        var credit = await ResolveAccountAsync(
            database,
            tenantId,
            active.LegalEntityId,
            body.CreditAccountCode,
            "creditAccountCode",
            cancellationToken);
        var control = await ResolveControlAccountAsync(
            database,
            tenantId,
            active.LegalEntityId,
            body.ControlAccountCode,
            cancellationToken);

        database.Entry(active).CurrentValues.SetValues(active with
        {
            IsActive = false,
            SupersededAt = now,
        });

        var version = new PostingRule
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RuleId = active.RuleId,
            Version = active.Version + 1,
            LegalEntityId = active.LegalEntityId,
            EventType = active.EventType,
            DebitAccountId = debit.Id,
            CreditAccountId = credit.Id,
            ControlAccountId = control?.Id,
            EffectiveFrom = now,
            IsActive = true,
        };

        database.PostingRules.Add(version);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_RULE_VERSION_CONFLICT,
                "Another rule version for the legal entity and event type was activated concurrently.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.postingrule.version",
                "PostingRule",
                version.RuleId,
                version.LegalEntityId,
                new { version = active.Version },
                new
                {
                    version = version.Version,
                    debitAccountCode = debit.Code,
                    creditAccountCode = credit.Code,
                    controlAccountCode = control?.Code,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(version.Version);
        return Results.Created(
            $"/api/v1/posting-rules/{version.RuleId}",
            new PostingRuleVersionView(
                version.Id,
                version.RuleId,
                version.Version,
                version.LegalEntityId,
                version.EventType,
                debit.Code,
                credit.Code,
                control?.Code,
                true,
                version.EffectiveFrom));
    }

}
