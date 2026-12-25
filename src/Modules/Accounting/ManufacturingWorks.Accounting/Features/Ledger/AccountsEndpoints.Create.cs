using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class AccountsEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail, IHttpContextAccessor httpContextAccessor, ClaimsPrincipal principal,
        HttpContext httpContext, AccountCreateRequest body, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var legalEntityId = AccountingRequest.RequireLegalEntityId(body.LegalEntityId);
        await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, legalEntityId, cancellationToken);

        var code = (body.Code ?? "").Trim().ToUpperInvariant();

        if (code.Length is 0 or > 32)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An account code is required and may not exceed 32 characters.",
                "code",
                "Required, at most 32 characters.");
        }

        var name = (body.Name ?? "").Trim();

        if (name.Length is 0 or > 128)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An account name is required and may not exceed 128 characters.",
                "name",
                "Required, at most 128 characters.");
        }

        var type = (body.Type ?? "").Trim();

        if (!AccountTypes.All.Contains(type))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_TYPE_INVALID,
                "The account type must be asset, liability, equity, revenue, or expense.",
                "type",
                "One of asset, liability, equity, revenue, expense.");
        }

        var normalBalance = (body.NormalBalance ?? "").Trim();

        if (!NormalBalances.All.Contains(normalBalance))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NORMAL_BALANCE_INVALID,
                "The normal balance must be debit or credit.",
                "normalBalance",
                "debit or credit.");
        }

        var expectedNormalBalance = type is AccountTypes.Asset or AccountTypes.Expense
            ? NormalBalances.Debit
            : NormalBalances.Credit;

        if (!string.Equals(normalBalance, expectedNormalBalance, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NORMAL_BALANCE_INVALID,
                $"An {type} account requires a {expectedNormalBalance} normal balance.",
                "normalBalance",
                expectedNormalBalance);
        }

        var controlKind = (body.ControlRole ?? "").Trim();

        if (controlKind.Length > 0 && !ControlKinds.All.Contains(controlKind))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CONTROL_ROLE_INVALID,
                "The control role is not a configured control kind.",
                "controlRole",
                ControlRoleDescription);
        }

        await Subledger.RequireActiveEntityAsync(legalEntities, legalEntityId, cancellationToken);

        var account = new Account
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            Version = 1,
            Code = code,
            Name = name,
            AccountType = type,
            NormalBalance = normalBalance,
            IsControl = controlKind.Length > 0,
            ControlKind = controlKind.Length > 0 ? controlKind : null,
            IsActive = true,
            CreatedAt = now
        };

        database.Accounts.Add(account);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_CODE_DUPLICATE,
                $"Account code {code} already exists for this legal entity.",
                "code",
                code);
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.account.create",
                "Account",
                account.Id,
                account.LegalEntityId,
                null,
                new { account.Code, account.Name, account.AccountType, account.NormalBalance, account.ControlKind }),
            cancellationToken);

        httpContext.SetVersionHeader(account.Version);
        return Results.Created($"/api/v1/accounts/{account.Id}", View(account));
    }
}
