using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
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
    bool? IsInclusive,
    string? Jurisdiction,
    string? ReportCode);

internal sealed record TaxCodeView(
    Guid Id,
    Guid LegalEntityId,
    string Code,
    decimal Rate,
    string Kind,
    Guid? AccountId,
    bool Recoverable,
    bool IsInclusive,
    bool Active,
    int Version,
    string Jurisdiction,
    string ReportCode);

internal sealed record TaxCodeUpdateRequest(
    decimal? Rate,
    string? Kind,
    Guid? AccountId,
    bool? Recoverable,
    bool? IsInclusive,
    bool? IsActive,
    string? Jurisdiction,
    string? ReportCode);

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
    int LineCount,
    string Jurisdiction,
    string ReportCode);

internal sealed record TaxReportView(
    ScopeView Scope,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    MoneyView TotalNet,
    MoneyView TotalTax,
    MoneyView TotalGross,
    IReadOnlyList<TaxReportLineView> Lines,
    string Jurisdiction,
    MoneyView NetPayable);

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

        if (await database.TaxCodes.AsNoTracking().AnyAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_TAX_CODE_DUPLICATE,
                $"Tax code {code} already exists for this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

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
                        && x.LegalEntityId == body.LegalEntityId
                        && x.Id == accountId
                        && x.IsActive,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.ACCOUNTING_ACCOUNT_MISSING,
                    "No active account matches accountId in the legal entity chart of accounts.",
                    new Dictionary<string, string> { ["accountId"] = accountId.ToString() });
        }

        var jurisdiction = body.Jurisdiction is null
            ? entity.CountryCode.Trim().ToUpperInvariant()
            : ParseJurisdiction(body.Jurisdiction);
        var reportCode = body.ReportCode is null ? code : ParseReportCode(body.ReportCode);

        var taxCode = new TaxCode
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Version = 1,
            Code = code,
            Rate = Amounts.RoundRate(rate),
            Kind = kind,
            AccountId = body.AccountId is { } id && id != Guid.Empty ? id : null,
            Recoverable = body.Recoverable ?? false,
            IsInclusive = body.IsInclusive ?? false,
            IsActive = true,
            Jurisdiction = jurisdiction,
            ReportCode = reportCode,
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
                $"Tax code {code} already exists for this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.taxcode.create",
                "TaxCode",
                taxCode.Id,
                taxCode.LegalEntityId,
                null,
                new { taxCode.Code, taxCode.Rate, taxCode.Kind, taxCode.AccountId, taxCode.Recoverable, taxCode.IsInclusive, taxCode.Jurisdiction, taxCode.ReportCode }),
            cancellationToken);

        httpContext.SetVersionHeader(taxCode.Version);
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
        taxCode.IsActive,
        taxCode.Version,
        taxCode.Jurisdiction,
        taxCode.ReportCode);

    private static string ParseJurisdiction(string value)
    {
        var jurisdiction = value.Trim().ToUpperInvariant();

        if (jurisdiction.Length != 2 || !jurisdiction.All(char.IsAsciiLetterUpper))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "jurisdiction must be a two-letter country code.",
                new Dictionary<string, string> { ["jurisdiction"] = "Two-letter country code." });
        }

        return jurisdiction;
    }

    private static string ParseReportCode(string value)
    {
        var reportCode = value.Trim().ToUpperInvariant();

        if (reportCode.Length is 0 or > 32 || !reportCode.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character) || character is '.' or '_' or '-'))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "reportCode must be at most 32 uppercase letters, digits, dots, underscores, or hyphens.",
                new Dictionary<string, string> { ["reportCode"] = "At most 32 characters: A-Z, 0-9, ., _, -." });
        }

        return reportCode;
    }

    internal static async Task<IResult> Update(
        Guid taxCodeId,
        TaxCodeUpdateRequest body,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ITaxCodeUsageReader taxCodeUsage,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM accounting.tax_codes
            WHERE tenant_id = {tenantId} AND id = {taxCodeId}
            FOR UPDATE
            """,
            cancellationToken);

        var taxCode = await database.TaxCodes
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == taxCodeId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax code matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, taxCode.LegalEntityId, cancellationToken);
        request.RequireVersion(taxCode.Version);

        var rate = body.Rate ?? taxCode.Rate;

        if (body.Rate is { } requestedRate && (requestedRate < 0m || requestedRate > 1m))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "rate must be between 0 and 1.",
                new Dictionary<string, string> { ["rate"] = "Between 0 and 1." });
        }

        rate = Amounts.RoundRate(rate);

        var kind = taxCode.Kind;

        if (body.Kind is not null)
        {
            kind = body.Kind.Trim().ToLowerInvariant();

            if (kind is not "input" and not "output")
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "kind must be input or output.",
                    new Dictionary<string, string> { ["kind"] = "input or output." });
            }
        }

        var accountId = taxCode.AccountId;

        if (body.AccountId is { } requestedAccountId)
        {
            if (requestedAccountId == Guid.Empty)
            {
                accountId = null;
            }
            else
            {
                var account = await database.Accounts
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId
                            && x.LegalEntityId == taxCode.LegalEntityId
                            && x.Id == requestedAccountId
                            && x.IsActive,
                        cancellationToken)
                    ?? throw new Rejection(
                        RejectionCodes.ACCOUNTING_ACCOUNT_MISSING,
                        "No active account matches accountId in the legal entity chart of accounts.",
                        new Dictionary<string, string> { ["accountId"] = requestedAccountId.ToString() });
                accountId = account.Id;
            }
        }

        var recoverable = body.Recoverable ?? taxCode.Recoverable;
        var isInclusive = body.IsInclusive ?? taxCode.IsInclusive;
        var isActive = body.IsActive ?? taxCode.IsActive;
        var jurisdiction = body.Jurisdiction is null ? taxCode.Jurisdiction : ParseJurisdiction(body.Jurisdiction);
        var reportCode = body.ReportCode is null ? taxCode.ReportCode : ParseReportCode(body.ReportCode);

        if (taxCode.IsActive
            && !isActive
            && await taxCodeUsage.HasActiveReferenceAsync(tenantId, taxCode.LegalEntityId, taxCode.Code, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TAX_CODE_IN_USE,
                "The tax code is referenced by active items or customer profiles.",
                new Dictionary<string, string> { ["taxCodeId"] = taxCode.Id.ToString() });
        }

        if (rate == taxCode.Rate
            && kind == taxCode.Kind
            && accountId == taxCode.AccountId
            && recoverable == taxCode.Recoverable
            && isInclusive == taxCode.IsInclusive
            && isActive == taxCode.IsActive
            && jurisdiction == taxCode.Jurisdiction
            && reportCode == taxCode.ReportCode)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(taxCode.Version);
            return Results.Ok(View(taxCode));
        }

        var updated = taxCode with
        {
            Rate = rate,
            Kind = kind,
            AccountId = accountId,
            Recoverable = recoverable,
            IsInclusive = isInclusive,
            IsActive = isActive,
            Jurisdiction = jurisdiction,
            ReportCode = reportCode,
            Version = taxCode.Version + 1,
        };

        database.Entry(taxCode).CurrentValues.SetValues(updated);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The tax code changed while the request was processed.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.taxcode.update",
                "TaxCode",
                taxCode.Id,
                taxCode.LegalEntityId,
                new
                {
                    taxCode.Code,
                    taxCode.Rate,
                    taxCode.Kind,
                    taxCode.AccountId,
                    taxCode.Recoverable,
                    taxCode.IsInclusive,
                    taxCode.IsActive,
                    taxCode.Jurisdiction,
                    taxCode.ReportCode,
                },
                new
                {
                    updated.Code,
                    updated.Rate,
                    updated.Kind,
                    updated.AccountId,
                    updated.Recoverable,
                    updated.IsInclusive,
                    updated.IsActive,
                    updated.Jurisdiction,
                    updated.ReportCode,
                    updated.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(View(updated));
    }
}
