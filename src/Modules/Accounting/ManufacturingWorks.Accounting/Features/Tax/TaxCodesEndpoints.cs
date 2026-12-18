using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record TaxCodeCreateRequest(
    Guid LegalEntityId,
    string? Code,
    decimal? Rate,
    string? Kind,
    Guid? AccountId,
    bool? Recoverable,
    bool? IsInclusive);

internal sealed record TaxCodeView(
    Guid Id,
    Guid LegalEntityId,
    string Code,
    decimal Rate,
    string Kind,
    Guid? AccountId,
    bool Recoverable,
    bool IsInclusive,
    bool Active);

internal sealed record ScopeView(
    Guid TenantId,
    IReadOnlyList<Guid> LegalEntityIds,
    string Currency,
    DateTimeOffset AsOf,
    string? Source);

internal sealed record TaxReportLineView(
    string TaxCode,
    decimal Rate,
    string Direction,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    bool Recoverable,
    int LineCount);

internal sealed record TaxReportView(
    ScopeView Scope,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    MoneyView TotalNet,
    MoneyView TotalTax,
    MoneyView TotalGross,
    IReadOnlyList<TaxReportLineView> Lines);

internal static class TaxCodesEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        TaxCodeCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var code = Subledger.RequiredText(body.Code, "code", 32).ToUpperInvariant();

        if (body.Rate is not { } rate || rate < 0m || rate > 1m)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "rate must be between 0 and 1.",
                new Dictionary<string, string> { ["rate"] = "Between 0 and 1." });
        }

        var kind = (body.Kind ?? "").Trim().ToLowerInvariant();

        if (kind is not "input" and not "output")
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "kind must be input or output.",
                new Dictionary<string, string> { ["kind"] = "input or output." });
        }

        if (body.AccountId is { } accountId && accountId != Guid.Empty)
        {
            var account = await database.Accounts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                        && x.Id == accountId
                        && x.IsActive,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.ACCOUNTING_ACCOUNT_MISSING,
                    "No active account matches accountId in the tenant chart of accounts.",
                    new Dictionary<string, string> { ["accountId"] = accountId.ToString() });
        }

        var taxCode = new TaxCode
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Code = code,
            Rate = Amounts.RoundRate(rate),
            Kind = kind,
            AccountId = body.AccountId is { } id && id != Guid.Empty ? id : null,
            Recoverable = body.Recoverable ?? false,
            IsInclusive = body.IsInclusive ?? false,
            IsActive = true,
            CreatedAt = now,
        };

        database.TaxCodes.Add(taxCode);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_TAX_CODE_DUPLICATE,
                $"Tax code {code} already exists for this tenant and legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.taxcode.create",
                "TaxCode",
                taxCode.Id,
                taxCode.LegalEntityId,
                null,
                new { taxCode.Code, taxCode.Rate, taxCode.Kind, taxCode.AccountId, taxCode.Recoverable, taxCode.IsInclusive }),
            cancellationToken);

        return Results.Created($"/api/v1/tax-codes/{taxCode.Id}", View(taxCode));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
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

        var query = database.TaxCodes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<TaxCodeView>(rows.Select(View).ToList(), page));
    }

    private static TaxCodeView View(TaxCode taxCode) => new(
        taxCode.Id,
        taxCode.LegalEntityId,
        taxCode.Code,
        taxCode.Rate,
        taxCode.Kind,
        taxCode.AccountId,
        taxCode.Recoverable,
        taxCode.IsInclusive,
        taxCode.IsActive);
}
