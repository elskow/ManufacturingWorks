using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionReportQueries
{
    internal static Task<List<ProductionReportConsumption>> ConsumptionsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid reportId,
        CancellationToken cancellationToken) =>
        database.ProductionReportConsumptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReportId == reportId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    internal static Task<List<ProductionReportOutput>> OutputsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid reportId,
        CancellationToken cancellationToken) =>
        database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReportId == reportId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static Task<List<ScrapRecord>> ScrapAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid reportId,
        CancellationToken cancellationToken) =>
        database.ScrapRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReportId == reportId)
            .OrderBy(x => x.OperationSequence)
            .ToListAsync(cancellationToken);

    internal static ProductionReportView View(
        ProductionReport report,
        string orderUom,
        string orderCurrency,
        IEnumerable<ProductionReportConsumption> consumptions,
        IEnumerable<ProductionReportOutput> outputs,
        IEnumerable<ScrapRecord> scrap,
        ProductionReportReversal? reversal = null)
    {
        var quantity = (decimal? value) => value is { } amount
            ? Format.Quantity(amount, orderUom)
            : null;
        var costs = ProductionCosts.Of(report);
        var currency = report.Currency ?? orderCurrency;
        var hasCost = report.LaborMinutes is not null
            || report.MachineMinutes is not null
            || report.OverheadPercentage is not null;

        return new ProductionReportView(
            report.Id,
            report.ProductionOrderId,
            report.ReportType,
            report.ReportNumber,
            report.OperationSequence,
            report.WorkCenterId,
            quantity(report.StartedQuantity),
            quantity(report.CompletedQuantity),
            quantity(report.RejectedQuantity),
            report.LaborRatePerHour?.ToString("0.00000000", CultureInfo.InvariantCulture),
            report.MachineRatePerHour?.ToString("0.00000000", CultureInfo.InvariantCulture),
            report.OverheadPercentage?.ToString("0.0000", CultureInfo.InvariantCulture),
            report.LaborMinutes,
            report.MachineMinutes,
            report.MovementValue is { } movement
                ? Format.Money(movement, report.Currency ?? "")
                : null,
            report.ConsumptionValue is { } consumption
                ? Format.Money(consumption, currency)
                : null,
            hasCost ? Format.Money(costs.Labor, currency) : null,
            hasCost ? Format.Money(costs.Machine, currency) : null,
            hasCost ? Format.Money(costs.Overhead, currency) : null,
            report.ReportedBy,
            report.ReportedAt,
            report.CreatedAt,
            consumptions
                .Select(x => new ProductionReportConsumptionView(
                    x.Id,
                    x.MaterialLineId,
                    x.OperationSequence,
                    x.ItemId,
                    x.LotId,
                    Format.Quantity(x.Quantity, x.Uom),
                    Format.Quantity(x.PlannedQuantity, x.Uom),
                    Format.Quantity(x.OverConsumptionQuantity, x.Uom),
                    x.OverrideReason,
                    x.MovementReference))
                .ToList(),
            outputs
                .OrderBy(x => x.LineNumber)
                .Select(x => new ProductionReportOutputView(
                    x.Id,
                    x.LineNumber,
                    x.ItemId,
                    x.LotId,
                    x.SerialId,
                    Format.Quantity(x.Quantity, x.Uom),
                    x.PlannedOutputPercentage.ToString("0.0000", CultureInfo.InvariantCulture),
                    x.YieldPercentage.ToString("0.0000", CultureInfo.InvariantCulture),
                    x.QualityStatus,
                    x.MovementReference,
                    x.UnitCost is { } unitCost
                        ? Format.Money(Amounts.RoundMoney(x.Quantity * unitCost), currency)
                        : null))
                .ToList(),
            scrap
                .OrderBy(x => x.OperationSequence)
                .Select(x => new ScrapRecordView(
                    x.Id,
                    x.OperationSequence,
                    x.ItemId,
                    Format.Quantity(x.Quantity, x.Uom),
                    x.Kind,
                    x.ReasonCode,
                    x.Note))
                .ToList(),
            reversal is not null,
            reversal?.Id,
            reversal?.Reason,
            reversal?.CreatedAt,
            reversal?.ReversalMovementReference);
    }

    internal static async Task<List<ProductionReportView>> ViewsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        ProductionOrder order,
        IReadOnlyList<ProductionReport> reports,
        CancellationToken cancellationToken)
    {
        if (reports.Count == 0)
        {
            return [];
        }

        var reportIds = reports.Select(x => x.Id).Distinct().ToList();
        var consumptions = await database.ProductionReportConsumptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && reportIds.Contains(x.ReportId))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var outputs = await database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && reportIds.Contains(x.ReportId))
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
        var scrap = await database.ScrapRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && reportIds.Contains(x.ReportId))
            .OrderBy(x => x.OperationSequence)
            .ToListAsync(cancellationToken);
        var reversals = await database.ProductionReportReversals
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && reportIds.Contains(x.OriginalReportId))
            .ToListAsync(cancellationToken);
        var reversalsByReport = reversals.ToDictionary(x => x.OriginalReportId);
        var consumptionsByReport = consumptions
            .GroupBy(x => x.ReportId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var outputsByReport = outputs
            .GroupBy(x => x.ReportId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var scrapByReport = scrap
            .GroupBy(x => x.ReportId)
            .ToDictionary(x => x.Key, x => x.ToList());

        return reports
            .Select(report => View(
                report,
                order.Uom,
                order.Currency,
                consumptionsByReport.GetValueOrDefault(report.Id, []),
                outputsByReport.GetValueOrDefault(report.Id, []),
                scrapByReport.GetValueOrDefault(report.Id, []),
                reversalsByReport.GetValueOrDefault(report.Id)))
            .ToList();
    }

    internal static async Task<List<ScrapHistoryView>> ScrapHistoryAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IReadOnlyList<ScrapRecord> records,
        CancellationToken cancellationToken)
    {
        if (records.Count == 0)
        {
            return [];
        }

        var reportIds = records.Select(x => x.ReportId).Distinct().ToList();
        var reports = await database.ProductionReports
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && reportIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        return records
            .Select(record =>
            {
                var report = reports[record.ReportId];

                return new ScrapHistoryView(
                    record.Id,
                    record.ProductionOrderId,
                    record.ReportId,
                    report.ReportNumber,
                    report.ReportType,
                    record.OperationSequence,
                    record.ItemId,
                    Format.Quantity(record.Quantity, record.Uom),
                    record.Kind,
                    record.ReasonCode,
                    record.Note,
                    report.ReportedBy,
                    report.ReportedAt,
                    record.CreatedAt);
            })
            .ToList();
    }

    internal static async Task<ProductionReportView> ViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        Guid reportId,
        CancellationToken cancellationToken)
    {
        var order = await ProductionOrderQueries.FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        var report = await database.ProductionReports
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == reportId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production report matches the identifier.");

        if (report.ProductionOrderId != productionOrderId)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key belongs to another production order.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another resource." });
        }

        var consumptions = await ConsumptionsAsync(database, tenantId, reportId, cancellationToken);
        var outputs = await OutputsAsync(database, tenantId, reportId, cancellationToken);
        var scrap = await ScrapAsync(database, tenantId, reportId, cancellationToken);
        var reversal = await database.ProductionReportReversals
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.OriginalReportId == reportId,
                cancellationToken);

        return View(report, order.Uom, order.Currency, consumptions, outputs, scrap, reversal);
    }

    internal static ProductionReportReversalView ReversalView(ProductionReportReversal reversal) =>
        new(
            reversal.Id,
            reversal.OriginalReportId,
            reversal.ProductionOrderId,
            reversal.Reason,
            reversal.ReversalMovementReference,
            reversal.CreatedBy,
            reversal.CreatedAt,
            reversal.Version);

    internal static MaterialReturnView MaterialReturnView(
        MaterialReturn materialReturn,
        IEnumerable<MaterialReturnLine> lines) =>
        new(
            materialReturn.Id,
            materialReturn.ProductionOrderId,
            materialReturn.ReturnNumber,
            materialReturn.LegalEntityId,
            materialReturn.Reason,
            materialReturn.MovementReference,
            materialReturn.CreatedBy,
            materialReturn.CreatedAt,
            materialReturn.Version,
            lines
                .OrderBy(x => x.Id)
                .Select(line => new MaterialReturnLineView(
                    line.Id,
                    line.MaterialLineId,
                    line.ItemId,
                    Format.Quantity(line.Quantity, line.Uom),
                    line.BaseQuantity,
                    line.BaseUom,
                    line.LotId,
                    line.SerialId,
                    line.WarehouseId,
                    line.StorageLocationId,
                    line.Reason))
                .ToList());

    internal static async Task<MaterialReturnView> MaterialReturnViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid materialReturnId,
        CancellationToken cancellationToken)
    {
        var materialReturn = await database.MaterialReturns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == materialReturnId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material return matches the identifier.");
        var lines = await database.MaterialReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.MaterialReturnId == materialReturnId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        return MaterialReturnView(materialReturn, lines);
    }

    internal static async Task<List<MaterialReturnView>> MaterialReturnViewsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IReadOnlyList<MaterialReturn> materialReturns,
        CancellationToken cancellationToken)
    {
        if (materialReturns.Count == 0)
        {
            return [];
        }

        var returnIds = materialReturns.Select(x => x.Id).Distinct().ToList();
        var lines = await database.MaterialReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && returnIds.Contains(x.MaterialReturnId))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var linesByReturn = lines
            .GroupBy(x => x.MaterialReturnId)
            .ToDictionary(x => x.Key, x => x.ToList());

        return materialReturns
            .Select(materialReturn => MaterialReturnView(
                materialReturn,
                linesByReturn.GetValueOrDefault(materialReturn.Id, [])))
            .ToList();
    }
}
