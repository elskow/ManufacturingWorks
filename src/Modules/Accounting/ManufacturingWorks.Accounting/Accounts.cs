using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record AccountCreateRequest(
    string? Code,
    string? Name,
    Guid LegalEntityId,
    string? Type,
    string? NormalBalance,
    string? ControlRole);

internal sealed record AccountUpdateRequest(string? Name, string? ControlRole, bool? Active);

internal static class AccountsEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = AccountingRequest.Limit(request);
        var cursor = AccountingRequest.Cursor(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var query = database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await AccountingPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? AccountingRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<AccountView>(rows.Select(View).ToList(), page));
    }

    internal static async Task<IResult> Create(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        AccountCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.AccountManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var code = (body.Code ?? "").Trim().ToUpperInvariant();

        if (code.Length is 0 or > 32)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "An account code is required and may not exceed 32 characters.",
                new Dictionary<string, string> { ["code"] = "Required, at most 32 characters." });
        }

        var name = (body.Name ?? "").Trim();

        if (name.Length is 0 or > 128)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "An account name is required and may not exceed 128 characters.",
                new Dictionary<string, string> { ["name"] = "Required, at most 128 characters." });
        }

        var type = (body.Type ?? "").Trim();

        if (!AccountTypes.All.Contains(type))
        {
            throw new Rejection(
                "ACCOUNTING_ACCOUNT_TYPE_INVALID",
                "The account type must be asset, liability, equity, revenue, or expense.",
                new Dictionary<string, string> { ["type"] = "One of asset, liability, equity, revenue, expense." });
        }

        var normalBalance = (body.NormalBalance ?? "").Trim();

        if (!NormalBalances.All.Contains(normalBalance))
        {
            throw new Rejection(
                "ACCOUNTING_NORMAL_BALANCE_INVALID",
                "The normal balance must be debit or credit.",
                new Dictionary<string, string> { ["normalBalance"] = "debit or credit." });
        }

        var controlKind = (body.ControlRole ?? "").Trim();

        if (controlKind.Length > 0 && !ControlKinds.All.Contains(controlKind))
        {
            throw new Rejection(
                "ACCOUNTING_CONTROL_ROLE_INVALID",
                "The control role is not a configured control kind.",
                new Dictionary<string, string> { ["controlRole"] = "inventory, wip, production_variance, ap, ar, tax, tax_output, tax_input, revenue, expense, gr_ir, or bank." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var account = new Account
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Version = 1,
            Code = code,
            Name = name,
            AccountType = type,
            NormalBalance = normalBalance,
            IsControl = controlKind.Length > 0,
            ControlKind = controlKind.Length > 0 ? controlKind : null,
            IsActive = true,
            CreatedAt = now,
        };

        database.Accounts.Add(account);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "ACCOUNTING_ACCOUNT_CODE_DUPLICATE",
                $"Account code {code} already exists for this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.account.create",
                "Account",
                account.Id,
                account.LegalEntityId,
                null,
                new { account.Code, account.Name, account.AccountType, account.NormalBalance, account.ControlKind }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{account.Version}\"";
        return Results.Created($"/api/v1/accounts/{account.Id}", View(account));
    }

    internal static async Task<IResult> Get(
        Guid accountId,
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);

        var account = await database.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == accountId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No account matches the identifier.");

        httpContext.Response.Headers.ETag = $"\"{account.Version}\"";
        return Results.Ok(View(account));
    }

    internal static async Task<IResult> Update(
        Guid accountId,
        AccountingDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        AccountUpdateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.AccountManage);
        var tenantId = session.RequiredTenantId;

        var account = await database.Accounts
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == accountId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No account matches the identifier.");

        AccountingRequest.RequireVersion(request, account.Version);

        if (body.Active is not { } active)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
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
                    "PLATFORM_SETTING_VALUE_INVALID",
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
                    "ACCOUNTING_CONTROL_ROLE_INVALID",
                    "The control role is not a configured control kind.",
                    new Dictionary<string, string> { ["controlRole"] = "inventory, wip, production_variance, ap, ar, tax, tax_output, tax_input, revenue, expense, gr_ir, or bank." });
            }
        }

        if (account.IsControl && !string.Equals(controlKind, account.ControlKind, StringComparison.Ordinal))
        {
            var referenced = await database.PostingRules
                .AnyAsync(
                    x => x.TenantId == tenantId && x.IsActive && x.ControlAccountId == accountId,
                    cancellationToken);

            if (referenced)
            {
                throw new Rejection(
                    "ACCOUNTING_CONTROL_ACCOUNT_IN_USE",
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
                        x => x.TenantId == tenantId && x.IsActive && x.ControlAccountId == accountId,
                        cancellationToken);

                if (referenced)
                {
                    throw new Rejection(
                        "ACCOUNTING_CONTROL_ACCOUNT_IN_USE",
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
                        && entry.Status != JournalStatuses.Draft
                    select line.Id)
                .AnyAsync(cancellationToken);

            if (used)
            {
                throw new Rejection(
                    "ACCOUNTING_ACCOUNT_IN_USE",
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
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The account changed while the request was processed.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.account.update",
                "Account",
                account.Id,
                account.LegalEntityId,
                before,
                new { updated.Name, updated.IsActive, updated.ControlKind }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(View(updated));
    }

    private static AccountView View(Account account) => new(
        account.Id,
        account.Code,
        account.Name,
        account.LegalEntityId,
        account.AccountType,
        account.NormalBalance,
        account.ControlKind,
        account.IsActive,
        account.Version);
}
