using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class TaxReportsEndpoints
{
    internal static async Task<IResult> Get(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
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
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (periodFrom is not { } start || periodTo is not { } end)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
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
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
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
            Format.Money(Amounts.RoundMoney(line.Value.Net), legalEntity.BaseCurrency),
            Format.Money(Amounts.RoundMoney(line.Value.Tax), legalEntity.BaseCurrency),
            Format.Money(Amounts.RoundMoney(line.Value.Net + line.Value.Tax), legalEntity.BaseCurrency),
            false,
            line.Value.Count)));

        lines.AddRange(input.Select(line => new TaxReportLineView(
            line.TaxCode,
            line.TaxRate,
            "input",
            Format.Money(Amounts.RoundMoney(line.Net), legalEntity.BaseCurrency),
            Format.Money(Amounts.RoundMoney(line.Tax), legalEntity.BaseCurrency),
            Format.Money(Amounts.RoundMoney(line.Net + line.Tax), legalEntity.BaseCurrency),
            taxCodes.GetValueOrDefault(line.TaxCode)?.Recoverable ?? false,
            line.Count)));

        lines = lines
            .OrderBy(x => x.Direction)
            .ThenBy(x => x.TaxCode, StringComparer.Ordinal)
            .ToList();

        var totalNet = Amounts.RoundMoney(output.Sum(x => x.Value.Net) + input.Sum(x => x.Net));
        var totalTax = Amounts.RoundMoney(output.Sum(x => x.Value.Tax) + input.Sum(x => x.Tax));

        var report = new TaxReportView(
            new ScopeView(tenantId, [entity], legalEntity.BaseCurrency, now, "Accounting"),
            start,
            end,
            Format.Money(totalNet, legalEntity.BaseCurrency),
            Format.Money(totalTax, legalEntity.BaseCurrency),
            Format.Money(Amounts.RoundMoney(totalNet + totalTax), legalEntity.BaseCurrency),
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

        await auditTrail.Append(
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
