using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class AccountsEndpoints
{
    internal static async Task<IResult> Update(
        Guid accountId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        AccountUpdateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var account = await database.Accounts
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == accountId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No account matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, account.LegalEntityId, cancellationToken);

        request.RequireVersion(account.Version);

        if (body.Active is not { } active)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "active is required.",
                new Dictionary<string, string> { ["active"] = "Required." });
        }

        var name = account.Name;

        if (body.Name is not null)
        {
            name = body.Name.Trim();

            if (name.Length is 0 or > 128)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "An account name may not exceed 128 characters.",
                    new Dictionary<string, string> { ["name"] = "At most 128 characters." });
            }
        }

        var controlKind = account.ControlKind;

        if (body.ControlRole is not null)
        {
            controlKind = body.ControlRole.Trim();

            if (controlKind.Length > 0 && !ControlKinds.All.Contains(controlKind))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CONTROL_ROLE_INVALID,
                    "The control role is not a configured control kind.",
                    new Dictionary<string, string> { ["controlRole"] = "inventory, wip, production_variance, ap, ar, tax, tax_output, tax_input, revenue, expense, gr_ir, bank, or fx_gain_loss." });
            }
        }

        if (account.IsControl && !string.Equals(controlKind, account.ControlKind, StringComparison.Ordinal))
        {
            var referenced = await database.PostingRules
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == account.LegalEntityId
                        && x.IsActive
                        && x.ControlAccountId == accountId,
                    cancellationToken);

            if (referenced)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_IN_USE,
                    "An active posting rule references the account as its control account.",
                    new Dictionary<string, string> { ["accountId"] = accountId.ToString() });
            }
        }

        if (!active && account.IsActive)
        {
            if (account.IsControl)
            {
                var referenced = await database.PostingRules
                    .AnyAsync(
                        x => x.TenantId == tenantId
                        && x.LegalEntityId == account.LegalEntityId
                        && x.IsActive
                        && x.ControlAccountId == accountId,
                        cancellationToken);

                if (referenced)
                {
                    throw new Rejection(
                        RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_IN_USE,
                        "An active posting rule references the account as its control account.",
                        new Dictionary<string, string> { ["accountId"] = accountId.ToString() });
                }
            }

            var used = await (
                    from line in database.JournalLines
                    join entry in database.JournalEntries on line.JournalEntryId equals entry.Id
                    where line.TenantId == tenantId
                        && line.AccountId == accountId
                        && entry.TenantId == tenantId
                        && entry.LegalEntityId == account.LegalEntityId
                        && entry.Status != JournalStatuses.Draft
                    select line.Id)
                .AnyAsync(cancellationToken);

            if (used)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ACCOUNT_IN_USE,
                    "The account carries lines on posted entries and cannot be deactivated.",
                    new Dictionary<string, string> { ["accountId"] = accountId.ToString() });
            }
        }

        var before = new { account.Name, account.IsActive, account.ControlKind };
        var updated = account with
        {
            Name = name,
            IsControl = controlKind is { Length: > 0 },
            ControlKind = controlKind is { Length: > 0 } ? controlKind : null,
            IsActive = active,
            Version = account.Version + 1,
        };

        database.Entry(account).CurrentValues.SetValues(updated);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The account changed while the request was processed.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.account.update",
                "Account",
                account.Id,
                account.LegalEntityId,
                before,
                new { updated.Name, updated.IsActive, updated.ControlKind }),
            cancellationToken);

        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(View(updated));
    }

}
