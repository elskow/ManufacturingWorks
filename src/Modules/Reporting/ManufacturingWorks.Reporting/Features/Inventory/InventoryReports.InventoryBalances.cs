using System.Security.Claims;
using System.Text;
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
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? warehouseId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        var entity = scope.Entity;
        var reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        var currency = entity.BaseCurrency;

        InventoryBalanceReport Build(
            IReadOnlyList<InventoryBalanceRow> rows,
            IReadOnlyList<StockStatusTotal> totals,
            decimal totalValue) =>
            new(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    [entity],
                    "Inventory",
                    reportDate,
                    rows.Count),
                rows,
                totals,
                ReportFormat.Money(totalValue, currency));

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(Build([], [], 0m), [entity.LegalEntityId]);
        }

        var entries = await BalancesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            warehouseId,
            cancellationToken);
        var rows = entries
            .Select(entry => new InventoryBalanceRow(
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
                ReportFormat.Money(entry.AverageCost, currency),
                ReportFormat.Money(entry.Value, currency)))
            .ToList();

        var totals = entries
            .GroupBy(entry => entry.StockStatus)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new StockStatusTotal(
                group.Key,
                group.Count(),
                ReportFormat.Quantity(group.Sum(entry => entry.Quantity), ""),
                ReportFormat.Money(group.Sum(entry => entry.Value), currency)))
            .ToList();

        return Results.Ok(Build(rows, totals, entries.Sum(entry => entry.Value)));
    }

}
