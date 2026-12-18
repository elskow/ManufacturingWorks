using ManufacturingWorks.Contracts.Manufacturing;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

public sealed class WipControlFactsReader(ManufacturingDbContext database) : IWipControlFactsReader
{
    public async Task<decimal> GetWipValue(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset periodEndExclusive,
        CancellationToken cancellationToken)
    {
        var orderIds = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != ProductionOrderStatuses.Closed
                && x.Status != ProductionOrderStatuses.Cancelled)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        if (orderIds.Count == 0)
        {
            return 0m;
        }

        var reports = await database.ProductionReports
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && orderIds.Contains(x.ProductionOrderId)
                && x.ReportedAt < periodEndExclusive)
            .ToListAsync(cancellationToken);

        var total = 0m;

        foreach (var group in reports.GroupBy(x => x.ProductionOrderId))
        {
            var productionReports = group
                .Where(x => string.Equals(x.ReportType, ProductionReportTypes.Production, StringComparison.Ordinal))
                .ToList();

            var materialValue = Amounts.RoundMoney(group
                .Where(x => string.Equals(x.ReportType, ProductionReportTypes.MaterialIssue, StringComparison.Ordinal))
                .Sum(x => x.MovementValue ?? 0m)
                + productionReports.Sum(x => x.ConsumptionValue ?? 0m));

            var laborValue = 0m;
            var machineValue = 0m;
            var overheadValue = 0m;

            foreach (var report in productionReports)
            {
                var cost = ProductionCosts.Of(report);
                laborValue += cost.Labor;
                machineValue += cost.Machine;
                overheadValue += cost.Overhead;
            }

            laborValue = Amounts.RoundMoney(laborValue);
            machineValue = Amounts.RoundMoney(machineValue);
            overheadValue = Amounts.RoundMoney(overheadValue);

            var outputValue = Amounts.RoundMoney(productionReports.Sum(x => x.MovementValue ?? 0m));

            total += materialValue + laborValue + machineValue + overheadValue - outputValue;
        }

        return Amounts.RoundMoney(total);
    }
}
