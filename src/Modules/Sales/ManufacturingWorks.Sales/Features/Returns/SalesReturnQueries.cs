using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class SalesReturnQueries
{
    internal static Task<SalesReturn?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken) =>
        database.SalesReturns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesReturnId,
                cancellationToken);

    internal static async Task<SalesReturn> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.sales_returns
            WHERE tenant_id = {tenantId} AND id = {salesReturnId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.SalesReturns
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesReturnId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales return matches the identifier.");
    }

    internal static Task<List<SalesReturnLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken) =>
        database.SalesReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SalesReturnId == salesReturnId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static Task<List<SalesReturnLine>> LockLinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken) =>
        database.SalesReturnLines
            .Where(x => x.TenantId == tenantId && x.SalesReturnId == salesReturnId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static SalesReturnView View(
        SalesReturn salesReturn,
        IEnumerable<SalesReturnLine> lines) =>
        Map(salesReturn, lines, new Dictionary<Guid, LotContext?>());

    internal static async Task<SalesReturnView> ViewWithContextsAsync(
        SalesReturn salesReturn,
        IEnumerable<SalesReturnLine> lines,
        ILotContextReader? lotContexts,
        CancellationToken cancellationToken)
    {
        var lineRows = lines.ToList();
        var contexts = await LoadLotContextsAsync(
            salesReturn,
            lineRows,
            lotContexts,
            cancellationToken);
        return Map(salesReturn, lineRows, contexts);
    }

    internal static async Task<SalesReturnView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        ILotContextReader? lotContexts,
        CancellationToken cancellationToken)
    {
        var salesReturn = await FindAsync(database, tenantId, salesReturnId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales return matches the identifier.");

        var lines = await LinesAsync(database, tenantId, salesReturnId, cancellationToken);
        return await ViewWithContextsAsync(salesReturn, lines, lotContexts, cancellationToken);
    }

    private static async Task<IReadOnlyDictionary<Guid, LotContext?>> LoadLotContextsAsync(
        SalesReturn salesReturn,
        IReadOnlyList<SalesReturnLine> lines,
        ILotContextReader? lotContexts,
        CancellationToken cancellationToken)
    {
        var contexts = new Dictionary<Guid, LotContext?>();

        if (lotContexts is null || salesReturn.Status != SalesReturnStatuses.Authorized)
        {
            return contexts;
        }

        foreach (var lotId in lines
            .Where(x => x.LotId is not null)
            .Select(x => x.LotId!.Value)
            .Distinct())
        {
            contexts[lotId] = await lotContexts.GetLotContext(
                lotId,
                salesReturn.LegalEntityId,
                cancellationToken);
        }

        return contexts;
    }

    private static SalesReturnView Map(
        SalesReturn salesReturn,
        IEnumerable<SalesReturnLine> lines,
        IReadOnlyDictionary<Guid, LotContext?> contexts)
    {
        var lineViews = lines
            .OrderBy(x => x.LineNumber)
            .Select(line =>
            {
                var returnedStatus = string.IsNullOrWhiteSpace(line.StockStatus)
                    ? null
                    : line.StockStatus;
                var dispositionReference = string.IsNullOrWhiteSpace(line.DispositionReference)
                    ? null
                    : line.DispositionReference;
                var lotStatus = line.LotId is { } lotId
                    && contexts.TryGetValue(lotId, out var context)
                        ? context?.StockStatus
                        : null;
                var awaitingQualityDisposition = returnedStatus == StockStatuses.QualityHold
                    && (lotStatus is null || lotStatus == StockStatuses.QualityHold);

                return new SalesReturnLineView(
                    line.Id,
                    line.LineNumber,
                    line.SalesOrderLineId,
                    line.DeliveryRequestLineId,
                    line.ItemId,
                    line.WarehouseId,
                    line.StorageLocationId,
                    line.LotId,
                    line.SerialId,
                    line.Uom,
                    Format.Quantity(line.Quantity, line.Uom),
                    Format.Money(line.UnitPrice, line.Currency),
                    Format.Money(line.LineAmount, line.Currency),
                    returnedStatus,
                    dispositionReference,
                    lotStatus,
                    awaitingQualityDisposition);
            })
            .ToList();

        var headerStockStatus = string.IsNullOrWhiteSpace(salesReturn.StockStatus)
            ? lineViews.Select(x => x.StockStatus).FirstOrDefault(x => x is not null)
            : salesReturn.StockStatus;
        var headerDispositionReference = string.IsNullOrWhiteSpace(salesReturn.DispositionReference)
            ? lineViews.Select(x => x.DispositionReference).FirstOrDefault(x => x is not null)
            : salesReturn.DispositionReference;
        var awaitingQualityDisposition = lineViews.Any(x => x.AwaitingQualityDisposition)
            || (lineViews.Count == 0 && headerStockStatus == StockStatuses.QualityHold);

        return new SalesReturnView(
            salesReturn.Id,
            salesReturn.DocumentNumber,
            salesReturn.SalesOrderId,
            salesReturn.DeliveryRequestId,
            salesReturn.CustomerId,
            salesReturn.LegalEntityId,
            salesReturn.Status,
            salesReturn.Reason,
            salesReturn.AuthorizedAt,
            salesReturn.CancelledAt,
            salesReturn.CancellationReason,
            salesReturn.StockPostingId,
            salesReturn.StockPostingNumber,
            headerStockStatus,
            headerDispositionReference,
            awaitingQualityDisposition,
            salesReturn.CreditNoteId,
            salesReturn.AccountingReference,
            lineViews,
            salesReturn.Version);
    }
}
