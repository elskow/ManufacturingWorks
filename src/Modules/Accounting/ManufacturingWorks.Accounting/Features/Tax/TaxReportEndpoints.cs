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
        ClaimsPrincipal principal,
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

        var mapped = transactions
            .Select(transaction => new
            {
                transaction.TaxCode,
                transaction.Rate,
                transaction.Direction,
                transaction.Recoverable,
                Jurisdiction = string.IsNullOrWhiteSpace(transaction.Jurisdiction)
                    ? legalEntity.CountryCode.Trim().ToUpperInvariant()
                    : transaction.Jurisdiction.Trim().ToUpperInvariant(),
                ReportCode = string.IsNullOrWhiteSpace(transaction.ReportCode)
                    ? TaxTransactions.NormalizeCode(transaction.TaxCode)
                    : transaction.ReportCode.Trim().ToUpperInvariant(),
                transaction.TaxableAmount,
                transaction.TaxAmount,
            })
            .ToList();

        var groups = mapped
            .GroupBy(x => new { x.Jurisdiction, x.ReportCode, x.TaxCode, x.Rate, x.Direction, x.Recoverable })
            .Select(group => new
            {
                group.Key.Jurisdiction,
                group.Key.ReportCode,
                group.Key.TaxCode,
                group.Key.Rate,
                group.Key.Direction,
                group.Key.Recoverable,
                Net = Amounts.RoundMoney(group.Sum(x => x.TaxableAmount)),
                Tax = Amounts.RoundMoney(group.Sum(x => x.TaxAmount)),
                Count = group.Count(),
            })
            .OrderBy(x => x.Jurisdiction, StringComparer.Ordinal)
            .ThenBy(x => x.ReportCode, StringComparer.Ordinal)
            .ThenBy(x => x.Direction, StringComparer.Ordinal)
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
            line.Count,
            line.Jurisdiction,
            line.ReportCode)).ToList();

        var totalNet = Amounts.RoundMoney(groups.Sum(x => x.Net));
        var totalTax = Amounts.RoundMoney(groups.Sum(x => x.Tax));
        var outputTax = Amounts.RoundMoney(groups
            .Where(x => string.Equals(x.Direction, "output", StringComparison.Ordinal))
            .Sum(x => x.Tax));
        var recoverableInputTax = Amounts.RoundMoney(groups
            .Where(x => string.Equals(x.Direction, "input", StringComparison.Ordinal) && x.Recoverable)
            .Sum(x => x.Tax));

        var report = new TaxReportView(
            new ScopeView(tenantId, [entity], legalEntity.BaseCurrency, now, "Accounting"),
            start,
            end,
            Format.Money(totalNet, legalEntity.BaseCurrency),
            Format.Money(totalTax, legalEntity.BaseCurrency),
            Format.Money(Amounts.RoundMoney(totalNet + totalTax), legalEntity.BaseCurrency),
            lines,
            legalEntity.CountryCode.Trim().ToUpperInvariant(),
            Format.Money(Amounts.RoundMoney(outputTax - recoverableInputTax), legalEntity.BaseCurrency));

        return Results.Ok(report);
    }
}
