using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> StockAging(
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

        StockAgingReport Build(
            IReadOnlyList<StockAgingRow> rows,
            IReadOnlyList<StockAgingBucket> buckets,
            decimal valuationTotal,
            decimal controlBalance)
        {
            var difference = Amounts.RoundMoney(valuationTotal - controlBalance);
            var reconciled = difference == 0m;

            return new StockAgingReport(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    entities,
                    "Inventory",
                    reportDate,
                    rows.Count),
                reportDate,
                rows,
                buckets,
                new StockAgingReconciliation(
                    ReportFormat.Money(valuationTotal, currency),
                    ReportFormat.Money(controlBalance, currency),
                    ReportFormat.Money(difference, currency),
                    reconciled,
                    reconciled ? null : "REPORTING_RECONCILIATION_MISMATCH",
                    "Accounting"));
        }

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(Build([], [], 0m, 0m), [scope.RequestedEntityId]);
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
        var entries = await AgingAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            reportDate,
            asOfExclusive,
            entity.TimeZone,
            warehouseId,
            itemId,
            normalizedOwnership,
            ownerPartyId,
            cancellationToken);
        var rows = entries
            .Select(entry => new StockAgingRow(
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
                ReportFormat.Quantity(entry.Quantity, entry.Uom),
                ReportFormat.Money(entry.Value, currency),
                entry.LastReceiptDate,
                entry.DaysSinceReceipt,
                entry.Bucket))
            .ToList();

        var buckets = BucketOrder
            .Select(bucket =>
            {
                var bucketEntries = entries.Where(entry => entry.Bucket == bucket).ToList();

                return new StockAgingBucket(
                    bucket,
                    bucketEntries.Count,
                    ReportFormat.Quantity(
                        bucketEntries.Sum(entry => entry.Quantity),
                        AggregateUom(bucketEntries.Select(entry => entry.Uom))),
                    ReportFormat.Money(bucketEntries.Sum(entry => entry.Value), currency));
            })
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
            return ReportFailures.SourceUnavailable(Build([], [], 0m, 0m));
        }

        var controlBalance = Amounts.RoundMoney(read.Value.Rows
            .Where(row => string.Equals(row.ControlKind, "inventory", StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Balance));

        return Results.Ok(Build(rows, buckets, valuationTotal, controlBalance));
    }
}
