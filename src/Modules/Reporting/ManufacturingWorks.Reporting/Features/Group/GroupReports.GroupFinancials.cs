using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class GroupReports
{
    internal static async Task<IResult> GroupFinancials(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entities = await ReportScope.Entities(legalEntities, request, cancellationToken);

        var consolidateText = request.Query["consolidate"].ToString().Trim();
        var consolidateRequested = false;

        if (consolidateText.Length > 0 && !bool.TryParse(consolidateText, out consolidateRequested))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "consolidate must be true or false.",
                new Dictionary<string, string> { ["consolidate"] = "true or false." });
        }

        if (consolidateRequested)
        {
            throw new Rejection(
                "REPORTING_CONSOLIDATION_UNSUPPORTED",
                "Group consolidation with eliminations is not supported; request the arithmetic summary instead.",
                new Dictionary<string, string> { ["consolidate"] = "Omit or pass false." });
        }

        var currencies = entities
            .Select(entity => entity.BaseCurrency.Trim().ToUpperInvariant())
            .Where(currency => currency.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (currencies.Count > 1)
        {
            throw new Rejection(
                "REPORTING_CURRENCY_MIXED",
                "Included legal entities report in different base currencies; group figures cannot be summed without translation.",
                new Dictionary<string, string>
                {
                    ["legalEntityIds"] = string.Join(", ", currencies),
                });
        }

        var tenantId = session.RequiredTenantId;
        var reportDate = ReportScope.RetainedFrom;
        var rows = new List<GroupFinancialRow>();
        var inventoryTotal = 0m;
        var wipTotal = 0m;
        var receivableTotal = 0m;
        var payableTotal = 0m;
        var revenueTotal = 0m;

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;
            var periodStart = new DateOnly(entityDate.Year, entityDate.Month, 1);
            var entries = await FinancialAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                periodStart,
                entityDate,
                cancellationToken);

            foreach (var entry in entries)
            {
                var currency = string.IsNullOrWhiteSpace(entry.Currency) ? entity.BaseCurrency : entry.Currency;
                var inventoryValue = Amounts.RoundMoney(entry.InventoryValue);
                var wipValue = Amounts.RoundMoney(entry.WorkInProgress);
                var receivableValue = Amounts.RoundMoney(entry.AccountsReceivable);
                var payableValue = Amounts.RoundMoney(entry.AccountsPayable);
                var revenueValue = Amounts.RoundMoney(entry.Revenue);
                inventoryTotal = Amounts.RoundMoney(inventoryTotal + inventoryValue);
                wipTotal = Amounts.RoundMoney(wipTotal + wipValue);
                receivableTotal = Amounts.RoundMoney(receivableTotal + receivableValue);
                payableTotal = Amounts.RoundMoney(payableTotal + payableValue);
                revenueTotal = Amounts.RoundMoney(revenueTotal + revenueValue);

                rows.Add(new GroupFinancialRow(
                    entry.LegalEntityId,
                    entry.LegalEntityCode,
                    entry.LegalEntityName,
                    currency,
                    ReportFormat.Money(inventoryValue, currency),
                    ReportFormat.Money(wipValue, currency),
                    ReportFormat.Money(receivableValue, currency),
                    ReportFormat.Money(payableValue, currency),
                    ReportFormat.Money(revenueValue, currency)));
            }
        }

        var orderedRows = rows
            .OrderBy(row => row.LegalEntityCode, StringComparer.Ordinal)
            .ToList();
        var totalCurrency = currencies.FirstOrDefault() ?? (orderedRows.Count == 0 ? "" : orderedRows[0].Currency);

        return Results.Ok(new GroupFinancialReport(
            ReportScope.Envelope(tenantId, entities, "Accounting", reportDate, orderedRows.Count),
            reportDate,
            new DateOnly(reportDate.Year, reportDate.Month, 1),
            orderedRows,
            new GroupFinancialTotal(
                totalCurrency,
                ReportFormat.Money(inventoryTotal, totalCurrency),
                ReportFormat.Money(wipTotal, totalCurrency),
                ReportFormat.Money(receivableTotal, totalCurrency),
                ReportFormat.Money(payableTotal, totalCurrency),
                ReportFormat.Money(revenueTotal, totalCurrency)),
            false,
            "none"));
    }

    private static async Task<List<GroupFinancialEntry>> FinancialAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly periodStart,
        DateOnly asOf,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT le.id, COALESCE(le.code, ''), COALESCE(le.name, ''), COALESCE(le.base_currency, ''),
                   COALESCE(f.inventory_value, 0),
                   COALESCE(f.wip_value, 0),
                   COALESCE(f.ar_value, 0),
                   COALESCE(f.ap_value, 0),
                   COALESCE(f.revenue_value, 0)
            FROM platform.legal_entities le
            LEFT JOIN LATERAL (
                SELECT
                    SUM(CASE WHEN lower(COALESCE(a.control_kind, '')) = 'inventory'
                             THEN CASE WHEN a.normal_balance = 'credit' THEN jl.credit - jl.debit ELSE jl.debit - jl.credit END
                             ELSE 0 END) AS inventory_value,
                    SUM(CASE WHEN lower(COALESCE(a.control_kind, '')) = 'wip'
                             THEN CASE WHEN a.normal_balance = 'credit' THEN jl.credit - jl.debit ELSE jl.debit - jl.credit END
                             ELSE 0 END) AS wip_value,
                    SUM(CASE WHEN lower(COALESCE(a.control_kind, '')) = 'ar'
                             THEN CASE WHEN a.normal_balance = 'credit' THEN jl.credit - jl.debit ELSE jl.debit - jl.credit END
                             ELSE 0 END) AS ar_value,
                    SUM(CASE WHEN lower(COALESCE(a.control_kind, '')) = 'ap'
                             THEN CASE WHEN a.normal_balance = 'credit' THEN jl.credit - jl.debit ELSE jl.debit - jl.credit END
                             ELSE 0 END) AS ap_value,
                    SUM(CASE WHEN a.account_type = 'revenue'
                             THEN jl.credit - jl.debit
                             ELSE 0 END) AS revenue_value
                FROM accounting.journal_lines jl
                JOIN accounting.journal_entries je
                    ON je.id = jl.journal_entry_id AND je.tenant_id = jl.tenant_id
                JOIN accounting.accounts a
                    ON a.id = jl.account_id AND a.tenant_id = jl.tenant_id
                WHERE jl.tenant_id = @tenantId
                  AND je.legal_entity_id = le.id
                  AND je.status = 'posted'
                  AND je.entry_date <= @asOf
                  AND (
                      je.entry_date >= @periodStart
                      OR lower(COALESCE(a.control_kind, '')) IN ('inventory', 'wip', 'ar', 'ap')
                  )
            ) f ON true
            WHERE le.tenant_id = @tenantId
              AND le.id = @legalEntityId
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@periodStart", periodStart),
                new ReportParameter("@asOf", asOf),
            ],
            reader => new GroupFinancialEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                reader.Number(4),
                reader.Number(5),
                reader.Number(6),
                reader.Number(7),
                reader.Number(8)),
            cancellationToken);
    }

    private sealed record GroupFinancialEntry(
        Guid LegalEntityId,
        string LegalEntityCode,
        string LegalEntityName,
        string Currency,
        decimal InventoryValue,
        decimal WorkInProgress,
        decimal AccountsReceivable,
        decimal AccountsPayable,
        decimal Revenue);
}
