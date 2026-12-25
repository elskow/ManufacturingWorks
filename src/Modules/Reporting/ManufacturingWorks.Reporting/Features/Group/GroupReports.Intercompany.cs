using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class GroupReports
{
    internal static async Task<IResult> Intercompany(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IAccountingReporting accounting,
        IExchangeRateReader fxRates,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var reportDate = ReportScope.AsOfOrFallback(asOf);
        var groupCurrency = entities.FirstOrDefault()?.BaseCurrency ?? "";

        IntercompanyReport Build(IReadOnlyList<IntercompanyPairRow> rows) =>
            new(
                ReportScope.Envelope(tenantId, entities, "Accounting", reportDate, rows.Count) with { Currency = groupCurrency },
                reportDate,
                rows,
                false,
                "intercompany_balances");

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                Build([]),
                scope.RequestedEntityIds);
        }

        var included = entities.Select(entity => entity.LegalEntityId).ToHashSet();
        var pairs = new Dictionary<(Guid Seller, Guid Buyer, string Currency), PairAccumulator>();
        var rates = new Dictionary<string, decimal>(StringComparer.Ordinal);

        if (groupCurrency.Length > 0)
        {
            rates[groupCurrency] = 1m;
        }

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;

            var read = await AccountingSource.ReadAsync(
                token => accounting.GetIntercompanySummary(
                    new IntercompanySummaryQuery(
                        tenantId,
                        entity.LegalEntityId,
                        entityDate,
                        entity.BaseCurrency),
                    token),
                cancellationToken);

            if (!read.Available || read.Value is null)
            {
                return ReportFailures.SourceUnavailable(Build([]));
            }

            foreach (var item in read.Value.Items)
            {
                if (!included.Contains(item.CounterpartLegalEntityId))
                {
                    continue;
                }

                var itemCurrency = string.IsNullOrWhiteSpace(item.Currency)
                    ? entity.BaseCurrency
                    : item.Currency.Trim().ToUpperInvariant();

                if (!rates.TryGetValue(itemCurrency, out var rate))
                {
                    var foundRate = await fxRates.GetRateAsync(
                        tenantId,
                        itemCurrency,
                        groupCurrency,
                        entityDate,
                        cancellationToken);

                    if (foundRate is null)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                            $"No {itemCurrency}->{groupCurrency} group currency exchange rate is effective on or before {entityDate:yyyy-MM-dd}.",
                            new Dictionary<string, string> { ["currency"] = $"{itemCurrency}->{groupCurrency}" });
                    }

                    rate = foundRate.Value;
                    rates[itemCurrency] = rate;
                }

                var asSeller = Accumulator(pairs, entity.LegalEntityId, item.CounterpartLegalEntityId, groupCurrency);
                asSeller.Sales += Amounts.ConvertCurrency(item.InvoicedSalesAmount, rate);
                asSeller.Receivable += Amounts.ConvertCurrency(item.OpenReceivableAmount, rate);

                var asBuyer = Accumulator(pairs, item.CounterpartLegalEntityId, entity.LegalEntityId, groupCurrency);
                asBuyer.Purchases += Amounts.ConvertCurrency(item.InvoicedPurchasesAmount, rate);
                asBuyer.Payable += Amounts.ConvertCurrency(item.OpenPayableAmount, rate);
            }
        }

        var linkedPairs = await LinkedPairsAsync(database, tenantId, cancellationToken);

        foreach (var (seller, buyer) in linkedPairs)
        {
            if (!included.Contains(seller) || !included.Contains(buyer))
            {
                continue;
            }

            Accumulator(pairs, seller, buyer, groupCurrency);
        }

        var labels = await EntityLabelsAsync(
            database,
            tenantId,
            entities.Select(entity => entity.LegalEntityId).ToList(),
            cancellationToken);

        var linkedCounts = await LinkedOrderCountsAsync(database, tenantId, cancellationToken);
        var rows = new List<IntercompanyPairRow>();

        foreach (var ((seller, buyer, currency), pair) in pairs
            .OrderBy(x => x.Key.Seller)
            .ThenBy(x => x.Key.Buyer)
            .ThenBy(x => x.Key.Currency, StringComparer.Ordinal))
        {
            var counts = linkedCounts.GetValueOrDefault((seller, buyer));

            if (pair.Sales == 0m && pair.Purchases == 0m && pair.Receivable == 0m && pair.Payable == 0m
                && counts.SalesOrders == 0 && counts.PurchaseOrders == 0)
            {
                continue;
            }

            var receivable = Amounts.RoundMoney(pair.Receivable);
            var payable = Amounts.RoundMoney(pair.Payable);
            var elimination = Amounts.RoundMoney(Math.Min(receivable, payable));

            rows.Add(new IntercompanyPairRow(
                seller,
                labels.GetValueOrDefault(seller)?.Code ?? "",
                buyer,
                labels.GetValueOrDefault(buyer)?.Code ?? "",
                currency,
                ReportFormat.Money(Amounts.RoundMoney(pair.Sales), currency),
                ReportFormat.Money(Amounts.RoundMoney(pair.Purchases), currency),
                ReportFormat.Money(receivable, currency),
                ReportFormat.Money(payable, currency),
                ReportFormat.Money(elimination, currency),
                ReportFormat.Money(Amounts.RoundMoney(receivable - elimination), currency),
                ReportFormat.Money(Amounts.RoundMoney(payable - elimination), currency),
                counts.SalesOrders,
                counts.PurchaseOrders));
        }

        return Results.Ok(Build(rows));
    }

    private static async Task<List<(Guid Seller, Guid Buyer)>> LinkedPairsAsync(
        ReportingDbContext database,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT legal_entity_id, counterpart_legal_entity_id
            FROM sales.sales_orders
            WHERE tenant_id = @tenantId
              AND counterpart_legal_entity_id IS NOT NULL
              AND intercompany_purchase_order_id IS NOT NULL
            UNION
            SELECT counterpart_legal_entity_id, legal_entity_id
            FROM procurement.purchase_orders
            WHERE tenant_id = @tenantId
              AND counterpart_legal_entity_id IS NOT NULL
              AND intercompany_sales_order_id IS NOT NULL
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [new ReportParameter("@tenantId", tenantId)],
            reader => (reader.Identifier(0), reader.Identifier(1)),
            cancellationToken);
    }

    private static PairAccumulator Accumulator(
        Dictionary<(Guid Seller, Guid Buyer, string Currency), PairAccumulator> pairs,
        Guid seller,
        Guid buyer,
        string currency)
    {
        var key = (seller, buyer, currency);

        if (!pairs.TryGetValue(key, out var pair))
        {
            pair = new PairAccumulator();
            pairs[key] = pair;
        }

        return pair;
    }

    private static async Task<Dictionary<(Guid Seller, Guid Buyer), (int SalesOrders, int PurchaseOrders)>> LinkedOrderCountsAsync(
        ReportingDbContext database,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        const string salesSql =
            """
            SELECT legal_entity_id, counterpart_legal_entity_id, COUNT(*)::int
            FROM sales.sales_orders
            WHERE tenant_id = @tenantId
              AND counterpart_legal_entity_id IS NOT NULL
              AND intercompany_purchase_order_id IS NOT NULL
            GROUP BY legal_entity_id, counterpart_legal_entity_id
            """;
        const string purchaseSql =
            """
            SELECT counterpart_legal_entity_id, legal_entity_id, COUNT(*)::int
            FROM procurement.purchase_orders
            WHERE tenant_id = @tenantId
              AND counterpart_legal_entity_id IS NOT NULL
              AND intercompany_sales_order_id IS NOT NULL
            GROUP BY counterpart_legal_entity_id, legal_entity_id
            """;
        var parameters = new[] { new ReportParameter("@tenantId", tenantId) };
        var sales = await ReportingQuery.ReadAsync(
            database,
            salesSql,
            parameters,
            reader => new LinkedOrderCountRow(reader.Identifier(0), reader.Identifier(1), reader.Integer(2)),
            cancellationToken);
        var purchases = await ReportingQuery.ReadAsync(
            database,
            purchaseSql,
            parameters,
            reader => new LinkedOrderCountRow(reader.Identifier(0), reader.Identifier(1), reader.Integer(2)),
            cancellationToken);
        var counts = new Dictionary<(Guid Seller, Guid Buyer), (int SalesOrders, int PurchaseOrders)>();

        foreach (var row in sales)
        {
            counts[(row.Seller, row.Buyer)] = (row.Count, 0);
        }

        foreach (var row in purchases)
        {
            var key = (row.Seller, row.Buyer);
            counts[key] = (counts.GetValueOrDefault(key).SalesOrders, row.Count);
        }

        return counts;
    }

    private sealed record LinkedOrderCountRow(Guid Seller, Guid Buyer, int Count);

    private sealed class PairAccumulator
    {
        internal decimal Sales;
        internal decimal Purchases;
        internal decimal Receivable;
        internal decimal Payable;
    }
}
