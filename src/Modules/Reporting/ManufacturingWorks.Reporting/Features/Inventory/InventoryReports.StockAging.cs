using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> StockAging(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entity = await ReportScope.Entity(legalEntities, legalEntityId, cancellationToken);
        var reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        var (_, asOfExclusive) = ReportTime.UtcDay(reportDate, entity.TimeZone);
        var entries = await AgingAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            reportDate,
            asOfExclusive,
            entity.TimeZone,
            cancellationToken);

        var currency = entity.BaseCurrency;
        var rows = entries
            .Select(entry => new StockAgingRow(
                entry.LegalEntityId,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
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
                    ReportFormat.Quantity(bucketEntries.Sum(entry => entry.Quantity), ""),
                    ReportFormat.Money(bucketEntries.Sum(entry => entry.Value), currency));
            })
            .ToList();

        var valuationTotal = Amounts.RoundMoney(entries.Sum(entry => entry.Value));
        var controlBalance = Amounts.RoundMoney(await InventoryControlBalanceAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            reportDate,
            cancellationToken));
        var difference = Amounts.RoundMoney(valuationTotal - controlBalance);
        var reconciled = difference == 0m;

        return Results.Ok(new StockAgingReport(
            ReportScope.Envelope(
                session.RequiredTenantId,
                [entity],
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
                "Accounting")));
    }

}
