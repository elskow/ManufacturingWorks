using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> InventoryBalances(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IAccountingReporting accounting,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? warehouseId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var reportDate = ReportScope.AsOfOrFallback(asOf);
        var currency = scope.Entity?.BaseCurrency ?? "";

        StockAgingReconciliation Reconciliation(decimal valuationTotal, decimal controlBalance)
        {
            var difference = Amounts.RoundMoney(valuationTotal - controlBalance);
            var reconciled = difference == 0m;

            return new StockAgingReconciliation(
                ReportFormat.Money(valuationTotal, currency),
                ReportFormat.Money(controlBalance, currency),
                ReportFormat.Money(difference, currency),
                reconciled,
                reconciled ? null : "REPORTING_RECONCILIATION_MISMATCH",
                "Accounting");
        }

        InventoryBalanceReport Build(
            IReadOnlyList<InventoryBalanceRow> rows,
            IReadOnlyList<StockStatusTotal> totals,
            decimal totalValue,
            StockAgingReconciliation reconciliation) =>
            new(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    entities,
                    "Inventory",
                    reportDate,
                    rows.Count),
                rows,
                totals,
                ReportFormat.Money(totalValue, currency),
                reconciliation);

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(Build([], [], 0m, Reconciliation(0m, 0m)), [scope.RequestedEntityId]);
        }

        var entity = scope.Entity;
        reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        await ReportScope.ValidateFiltersAsync(
            database,
            session.RequiredTenantId,
            [entity.LegalEntityId],
            warehouseId,
            itemId,
            null,
            null,
            null,
            null,
            cancellationToken);
        var normalizedOwnership = ReportScope.Ownership(ownership);
        var (_, asOfExclusive) = ReportTime.UtcDay(reportDate, entity.TimeZone);
        var entries = await BalancesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            asOfExclusive,
            warehouseId,
            itemId,
            normalizedOwnership,
            ownerPartyId,
            cancellationToken);
        var rows = entries
            .Select(entry => new InventoryBalanceRow(
                entry.LegalEntityId,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
                entry.ItemCategoryId,
                entry.Uom,
                entry.WarehouseId,
                entry.WarehouseCode,
                entry.WarehouseName,
                entry.StorageLocationId,
                entry.StorageLocationCode,
                entry.StorageLocationName,
                entry.LotId,
                entry.LotCode,
                entry.SerialId,
                entry.StockStatus,
                entry.Ownership,
                entry.OwnerPartyId,
                ReportFormat.Quantity(entry.OnHand, entry.Uom),
                ReportFormat.Quantity(entry.Reserved, entry.Uom),
                ReportFormat.Quantity(entry.QualityHold, entry.Uom),
                ReportFormat.Quantity(entry.Blocked, entry.Uom),
                ReportFormat.Quantity(entry.InTransit, entry.Uom),
                ReportFormat.Quantity(entry.Scrap, entry.Uom),
                ReportFormat.Money(entry.UnitCost, currency),
                ReportFormat.Money(entry.Value, currency),
                entry.LastReceiptAt is { } lastReceipt
                    ? ReportTime.LocalDate(lastReceipt, entity.TimeZone)
                    : null))
            .ToList();

        var statusValues = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["available"] = entries.Sum(entry => entry.AvailableValue),
            ["quality_hold"] = entries.Sum(entry => entry.QualityHoldValue),
            ["blocked"] = entries.Sum(entry => entry.BlockedValue),
            ["in_transit"] = entries.Sum(entry => entry.InTransitValue),
            ["scrap"] = 0m,
        };
        var totals = new[]
            {
                ("available", entries.Where(entry => entry.OnHand - entry.QualityHold - entry.Blocked > 0).Sum(entry => entry.OnHand - entry.QualityHold - entry.Blocked)),
                ("quality_hold", entries.Sum(entry => entry.QualityHold)),
                ("blocked", entries.Sum(entry => entry.Blocked)),
                ("in_transit", entries.Sum(entry => entry.InTransit)),
                ("scrap", entries.Sum(entry => entry.Scrap)),
            }
            .Where(status => status.Item2 > 0m)
            .Select(status => new StockStatusTotal(
                status.Item1,
                entries.Count(entry => StatusQuantity(entry, status.Item1) > 0m),
                ReportFormat.Quantity(
                    status.Item2,
                    AggregateUom(entries
                        .Where(entry => StatusQuantity(entry, status.Item1) > 0m)
                        .Select(entry => entry.Uom))),
                ReportFormat.Money(statusValues[status.Item1], currency)))
            .OrderBy(total => total.Status, StringComparer.Ordinal)
            .ToList();

        var valuationTotal = Amounts.RoundMoney(entries.Sum(entry => entry.Value));
        var read = await AccountingSource.ReadAsync(
            token => accounting.GetControlBalances(
                new ControlBalancesQuery(
                    session.RequiredTenantId,
                    entity.LegalEntityId,
                    reportDate,
                    currency,
                    ["inventory"]),
                token),
            cancellationToken);

        if (!read.Available || read.Value is null)
        {
            return ReportFailures.SourceUnavailable(Build([], [], 0m, Reconciliation(0m, 0m)));
        }

        var controlBalance = Amounts.RoundMoney(read.Value.Rows
            .Where(row => string.Equals(row.ControlKind, "inventory", StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Balance));

        return Results.Ok(Build(rows, totals, valuationTotal, Reconciliation(valuationTotal, controlBalance)));
    }

    private static decimal StatusQuantity(BalanceEntry entry, string status) => status switch
    {
        "available" => entry.OnHand - entry.QualityHold - entry.Blocked,
        "quality_hold" => entry.QualityHold,
        "blocked" => entry.Blocked,
        "in_transit" => entry.InTransit,
        "scrap" => entry.Scrap,
        _ => 0m,
    };
}
