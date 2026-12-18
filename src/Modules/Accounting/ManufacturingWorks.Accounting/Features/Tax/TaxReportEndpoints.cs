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
        IScopeAuthorizer scopeAuthorizer,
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
        var tenantId = session.RequiredTenantId;

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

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

        var transactions = await (
                from transaction in database.TaxTransactions
                join journal in database.JournalEntries on transaction.JournalEntryId equals journal.Id
                where transaction.TenantId == tenantId
                    && journal.TenantId == tenantId
                    && transaction.LegalEntityId == entity
                    && journal.LegalEntityId == entity
                    && journal.Status == JournalStatuses.Posted
                    && transaction.EntryDate >= start
                    && transaction.EntryDate <= end
                select transaction)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var groups = transactions
            .GroupBy(x => new { x.TaxCode, x.Rate, x.Direction, x.Recoverable })
            .Select(group => new
            {
                group.Key.TaxCode,
                group.Key.Rate,
                group.Key.Direction,
                group.Key.Recoverable,
                Net = Amounts.RoundMoney(group.Sum(x => x.TaxableAmount)),
                Tax = Amounts.RoundMoney(group.Sum(x => x.TaxAmount)),
                Count = group.Count(),
            })
            .OrderBy(x => x.Direction, StringComparer.Ordinal)
            .ThenBy(x => x.TaxCode, StringComparer.Ordinal)
            .ThenBy(x => x.Rate)
            .ToList();

        var lines = groups.Select(line => new TaxReportLineView(
            line.TaxCode,
            line.Rate,
            line.Direction,
            Format.Money(line.Net, legalEntity.BaseCurrency),
            Format.Money(line.Tax, legalEntity.BaseCurrency),
            Format.Money(Amounts.RoundMoney(line.Net + line.Tax), legalEntity.BaseCurrency),
            line.Recoverable,
            line.Count)).ToList();

        var totalNet = Amounts.RoundMoney(groups.Sum(x => x.Net));
        var totalTax = Amounts.RoundMoney(groups.Sum(x => x.Tax));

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
