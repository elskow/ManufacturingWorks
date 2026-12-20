using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class GroupReports
{
    internal static async Task<IResult> GroupFinancials(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IAccountingReporting accounting,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var entities = scope.Entities;

        var currencies = entities
            .Select(entity => entity.BaseCurrency.Trim().ToUpperInvariant())
            .Where(currency => currency.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var tenantId = session.RequiredTenantId;
        var reportDate = ReportScope.AsOfOrFallback(asOf);

        var totalCurrency = currencies.FirstOrDefault() ?? entities[0].BaseCurrency;

        GroupFinancialReport Build(
            IReadOnlyList<GroupFinancialRow> rows,
            decimal inventoryTotal,
            decimal wipTotal,
            decimal receivableTotal,
            decimal payableTotal,
            decimal revenueTotal)
        {
            var orderedRows = rows
                .OrderBy(row => row.LegalEntityCode, StringComparer.Ordinal)
                .ToList();

            return new GroupFinancialReport(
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
                "none");
        }

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                Build([], 0m, 0m, 0m, 0m, 0m),
                entities.Select(entity => entity.LegalEntityId).ToList());
        }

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

        var entityMonths = new List<(Guid LegalEntityId, int Year, int Month)>();

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;
            entityMonths.Add((entity.LegalEntityId, entityDate.Year, entityDate.Month));
        }

        await EnsureClosedMonthsAsync(database, tenantId, entityMonths, cancellationToken);

        var rows = new List<GroupFinancialRow>();
        var inventoryTotal = 0m;
        var wipTotal = 0m;
        var receivableTotal = 0m;
        var payableTotal = 0m;
        var revenueTotal = 0m;
        var labels = await EntityLabelsAsync(
            database,
            tenantId,
            entities.Select(entity => entity.LegalEntityId).ToList(),
            cancellationToken);

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            var periodStart = new DateOnly(entityDate.Year, entityDate.Month, 1);
            var controlsRead = await AccountingSource.ReadAsync(
                token => accounting.GetControlBalances(
                    new ControlBalancesQuery(
                        tenantId,
                        entity.LegalEntityId,
                        entityDate,
                        entity.BaseCurrency,
                        ["inventory", "wip", "ar", "ap"]),
                    token),
                cancellationToken);

            if (!controlsRead.Available)
            {
                return ReportFailures.SourceUnavailable(Build([], 0m, 0m, 0m, 0m, 0m));
            }

            var controls = controlsRead.Value;
            if (controls is null)
            {
                return ReportFailures.SourceUnavailable(Build([], 0m, 0m, 0m, 0m, 0m));
            }

            var incomeRead = await AccountingSource.ReadAsync(
                token => accounting.GetFinancialStatement(
                    new FinancialStatementQuery(
                        tenantId,
                        entity.LegalEntityId,
                        "income-statement",
                        periodStart,
                        entityDate,
                        entity.BaseCurrency),
                    token),
                cancellationToken);

            if (!incomeRead.Available)
            {
                return ReportFailures.SourceUnavailable(Build([], 0m, 0m, 0m, 0m, 0m));
            }

            var income = incomeRead.Value;
            if (income is null)
            {
                return ReportFailures.SourceUnavailable(Build([], 0m, 0m, 0m, 0m, 0m));
            }

            var label = labels.GetValueOrDefault(entity.LegalEntityId);
            var currency = entity.BaseCurrency;
            var inventoryValue = Amounts.RoundMoney(ControlBalance(controls, "inventory"));
            var wipValue = Amounts.RoundMoney(ControlBalance(controls, "wip"));
            var receivableValue = Amounts.RoundMoney(ControlBalance(controls, "ar"));
            var payableValue = Amounts.RoundMoney(ControlBalance(controls, "ap"));
            var revenueValue = Amounts.RoundMoney(SectionAmount(income, "revenue"));

            inventoryTotal = Amounts.RoundMoney(inventoryTotal + inventoryValue);
            wipTotal = Amounts.RoundMoney(wipTotal + wipValue);
            receivableTotal = Amounts.RoundMoney(receivableTotal + receivableValue);
            payableTotal = Amounts.RoundMoney(payableTotal + payableValue);
            revenueTotal = Amounts.RoundMoney(revenueTotal + revenueValue);

            rows.Add(new GroupFinancialRow(
                entity.LegalEntityId,
                label?.Code ?? "",
                label?.Name ?? "",
                currency,
                ReportFormat.Money(inventoryValue, currency),
                ReportFormat.Money(wipValue, currency),
                ReportFormat.Money(receivableValue, currency),
                ReportFormat.Money(payableValue, currency),
                ReportFormat.Money(revenueValue, currency)));
        }

        return Results.Ok(Build(rows, inventoryTotal, wipTotal, receivableTotal, payableTotal, revenueTotal));
    }

    private static async Task<Dictionary<Guid, EntityLabel>> EntityLabelsAsync(
        ReportingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken)
    {
        if (legalEntityIds.Count == 0)
        {
            return [];
        }

        const string sql =
            """
            SELECT id, COALESCE(code, ''), COALESCE(name, '')
            FROM platform.legal_entities
            WHERE tenant_id = @tenantId
              AND id = ANY(@legalEntityIds)
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityIds", legalEntityIds.ToArray()),
            ],
            reader => new EntityLabel(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2)),
            cancellationToken);

        return rows.ToDictionary(row => row.LegalEntityId);
    }

    private static async Task EnsureClosedMonthsAsync(
        ReportingDbContext database,
        Guid tenantId,
        IReadOnlyList<(Guid LegalEntityId, int Year, int Month)> entityMonths,
        CancellationToken cancellationToken)
    {
        if (entityMonths.Count == 0)
        {
            return;
        }

        const string sql =
            """
            SELECT legal_entity_id, year, month
            FROM accounting.fiscal_periods
            WHERE tenant_id = @tenantId
              AND status = 'closed'
              AND legal_entity_id = ANY(@legalEntityIds)
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityIds", entityMonths.Select(x => x.LegalEntityId).Distinct().ToArray()),
            ],
            reader => (reader.Identifier(0), reader.Integer(1), reader.Integer(2)),
            cancellationToken);
        var closed = rows.ToHashSet();

        var missing = entityMonths
            .Where(x => !closed.Contains((x.LegalEntityId, x.Year, x.Month)))
            .ToList();

        if (missing.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.REPORTING_DATA_UNAVAILABLE,
                "Group financials require a closed fiscal month for every included legal entity.",
                new Dictionary<string, string>
                {
                    ["legalEntityIds"] = string.Join(", ", missing.Select(x => x.LegalEntityId).Distinct()),
                    ["periodMonths"] = string.Join(", ", missing
                        .Select(x => $"{x.Year:D4}-{x.Month:D2}")
                        .Distinct(StringComparer.Ordinal)),
                });
        }
    }

    private static decimal ControlBalance(ControlBalancesResult result, string controlKind) =>
        result.Rows
            .Where(row => string.Equals(row.ControlKind, controlKind, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Balance);

    private static decimal SectionAmount(FinancialStatementResult result, string section) =>
        result.Sections
            .FirstOrDefault(row => string.Equals(row.Section, section, StringComparison.Ordinal))
            ?.Amount ?? 0m;

    private sealed record EntityLabel(Guid LegalEntityId, string Code, string Name);
}
