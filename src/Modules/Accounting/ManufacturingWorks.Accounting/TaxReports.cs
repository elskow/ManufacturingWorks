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
    bool? Recoverable);

internal sealed record TaxCodeView(
    Guid Id,
    Guid LegalEntityId,
    string Code,
    decimal Rate,
    string Kind,
    Guid? AccountId,
    bool Recoverable,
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
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        TaxCodeCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.SubledgerManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var code = Subledger.RequiredText(body.Code, "code", 32).ToUpperInvariant();

        if (body.Rate is not { } rate || rate < 0m || rate > 1m)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "rate must be between 0 and 1.",
                new Dictionary<string, string> { ["rate"] = "Between 0 and 1." });
        }

        var kind = (body.Kind ?? "").Trim().ToLowerInvariant();

        if (kind is not "input" and not "output")
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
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
                    "ACCOUNTING_ACCOUNT_MISSING",
                    "No active account matches accountId for the legal entity.",
                    new Dictionary<string, string> { ["accountId"] = accountId.ToString() });
        }

        var taxCode = new TaxCode
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Code = code,
            Rate = AccountingFormat.RoundRate(rate),
            Kind = kind,
            AccountId = body.AccountId is { } id && id != Guid.Empty ? id : null,
            Recoverable = body.Recoverable ?? false,
            IsActive = true,
            CreatedAt = now,
        };

        database.TaxCodes.Add(taxCode);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "ACCOUNTING_TAX_CODE_DUPLICATE",
                $"Tax code {code} already exists for this tenant and legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.taxcode.create",
                "TaxCode",
                taxCode.Id,
                taxCode.LegalEntityId,
                null,
                new { taxCode.Code, taxCode.Rate, taxCode.Kind, taxCode.AccountId, taxCode.Recoverable }),
            cancellationToken);

        return Results.Created($"/api/v1/tax-codes/{taxCode.Id}", View(taxCode));
    }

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

        var query = database.TaxCodes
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
        taxCode.IsActive);
}

internal static class TaxReportsEndpoints
{
    internal static async Task<IResult> Get(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        Guid? legalEntityId,
        DateOnly? periodFrom,
        DateOnly? periodTo,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (periodFrom is not { } start || periodTo is not { } end)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "periodFrom and periodTo are required.",
                new Dictionary<string, string>
                {
                    ["periodFrom"] = "Required.",
                    ["periodTo"] = "Required.",
                });
        }

        if (end < start)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "periodTo may not precede periodFrom.",
                new Dictionary<string, string> { ["periodTo"] = "On or after periodFrom." });
        }

        var legalEntity = await legalEntities.Get(entity, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var outputInvoices = await (
                from line in database.CustomerInvoiceLines
                join invoice in database.CustomerInvoices on line.CustomerInvoiceId equals invoice.Id
                where line.TenantId == tenantId
                    && invoice.TenantId == tenantId
                    && invoice.LegalEntityId == entity
                    && invoice.Status != SubledgerStatuses.Draft
                    && invoice.InvoiceDate >= start
                    && invoice.InvoiceDate <= end
                group line by new { line.TaxCode, line.TaxRate }
                into grouped
                select new
                {
                    grouped.Key.TaxCode,
                    grouped.Key.TaxRate,
                    Net = grouped.Sum(x => x.NetAmount),
                    Tax = grouped.Sum(x => x.TaxAmount),
                    Count = grouped.Count(),
                })
            .ToListAsync(cancellationToken);

        var outputCredits = await (
                from line in database.CustomerCreditNoteLines
                join note in database.CustomerCreditNotes on line.CreditNoteId equals note.Id
                join taxCode in database.TaxCodes on new { line.TenantId, note.LegalEntityId, TaxCode = line.TaxCode ?? "" }
                    equals new { taxCode.TenantId, taxCode.LegalEntityId, TaxCode = taxCode.Code }
                where line.TenantId == tenantId
                    && note.TenantId == tenantId
                    && note.LegalEntityId == entity
                    && note.Status == SubledgerStatuses.Posted
                    && note.CreditDate >= start
                    && note.CreditDate <= end
                group line by new { line.TaxCode, taxCode.Rate }
                into grouped
                select new
                {
                    grouped.Key.TaxCode,
                    TaxRate = grouped.Key.Rate,
                    Net = grouped.Sum(x => x.NetAmount),
                    Tax = grouped.Sum(x => x.TaxAmount),
                    Count = grouped.Count(),
                })
            .ToListAsync(cancellationToken);

        var output = new Dictionary<(string TaxCode, decimal TaxRate), (decimal Net, decimal Tax, int Count)>();

        foreach (var line in outputInvoices)
        {
            var key = (line.TaxCode, line.TaxRate);
            var current = output.GetValueOrDefault(key);
            output[key] = (current.Net + line.Net, current.Tax + line.Tax, current.Count + line.Count);
        }

        foreach (var line in outputCredits)
        {
            var key = (line.TaxCode ?? "", line.TaxRate);
            var current = output.GetValueOrDefault(key);
            output[key] = (current.Net - line.Net, current.Tax - line.Tax, current.Count + line.Count);
        }

        var input = await (
                from line in database.SupplierInvoiceLines
                join invoice in database.SupplierInvoices on line.SupplierInvoiceId equals invoice.Id
                where line.TenantId == tenantId
                    && invoice.TenantId == tenantId
                    && invoice.LegalEntityId == entity
                    && invoice.Status != SubledgerStatuses.Draft
                    && invoice.InvoiceDate >= start
                    && invoice.InvoiceDate <= end
                group line by new { line.TaxCode, line.TaxRate }
                into grouped
                select new
                {
                    grouped.Key.TaxCode,
                    grouped.Key.TaxRate,
                    Net = grouped.Sum(x => x.NetAmount),
                    Tax = grouped.Sum(x => x.TaxAmount),
                    Count = grouped.Count(),
                })
            .ToListAsync(cancellationToken);

        var codes = output.Keys.Select(x => x.TaxCode)
            .Concat(input.Select(x => x.TaxCode))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var taxCodes = await database.TaxCodes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity && codes.Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, StringComparer.Ordinal, cancellationToken);

        var lines = new List<TaxReportLineView>(output.Count + input.Count);

        lines.AddRange(output.Select(line => new TaxReportLineView(
            line.Key.TaxCode,
            line.Key.TaxRate,
            "output",
            AccountingFormat.Money(AccountingFormat.RoundMoney(line.Value.Net), legalEntity.BaseCurrency),
            AccountingFormat.Money(AccountingFormat.RoundMoney(line.Value.Tax), legalEntity.BaseCurrency),
            AccountingFormat.Money(AccountingFormat.RoundMoney(line.Value.Net + line.Value.Tax), legalEntity.BaseCurrency),
            false,
            line.Value.Count)));

        lines.AddRange(input.Select(line => new TaxReportLineView(
            line.TaxCode,
            line.TaxRate,
            "input",
            AccountingFormat.Money(AccountingFormat.RoundMoney(line.Net), legalEntity.BaseCurrency),
            AccountingFormat.Money(AccountingFormat.RoundMoney(line.Tax), legalEntity.BaseCurrency),
            AccountingFormat.Money(AccountingFormat.RoundMoney(line.Net + line.Tax), legalEntity.BaseCurrency),
            taxCodes.GetValueOrDefault(line.TaxCode)?.Recoverable ?? false,
            line.Count)));

        lines = lines
            .OrderBy(x => x.Direction)
            .ThenBy(x => x.TaxCode, StringComparer.Ordinal)
            .ToList();

        var totalNet = AccountingFormat.RoundMoney(output.Sum(x => x.Value.Net) + input.Sum(x => x.Net));
        var totalTax = AccountingFormat.RoundMoney(output.Sum(x => x.Value.Tax) + input.Sum(x => x.Tax));

        var report = new TaxReportView(
            new ScopeView(tenantId, [entity], legalEntity.BaseCurrency, now, "Accounting"),
            start,
            end,
            AccountingFormat.Money(totalNet, legalEntity.BaseCurrency),
            AccountingFormat.Money(totalTax, legalEntity.BaseCurrency),
            AccountingFormat.Money(AccountingFormat.RoundMoney(totalNet + totalTax), legalEntity.BaseCurrency),
            lines);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "TaxReportGenerated",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = entity,
                    periodFrom = start,
                    periodTo = end,
                    currency = legalEntity.BaseCurrency,
                    lineCount = lines.Count,
                    totalNet,
                    totalTax,
                    generatedAt = now,
                },
                now,
                httpContext.TraceIdentifier));

        await database.SaveChangesAsync(cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.tax_report.generate",
                "TaxReport",
                eventId,
                entity,
                null,
                new
                {
                    periodFrom = start,
                    periodTo = end,
                    lineCount = lines.Count,
                    totalNet,
                    totalTax,
                }),
            cancellationToken);

        return Results.Ok(report);
    }
}
