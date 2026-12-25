using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using Microsoft.EntityFrameworkCore;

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
        Map(salesReturn, lines, new Dictionary<Guid, LotContext>());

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

    internal static async Task<IReadOnlyList<SalesReturnView>> ViewsWithContextsAsync(
        IReadOnlyList<SalesReturn> salesReturns,
        IReadOnlyDictionary<Guid, List<SalesReturnLine>> linesByReturn,
        ILotContextReader? lotContexts,
        CancellationToken cancellationToken)
    {
        var contextsByEntity = new Dictionary<Guid, IReadOnlyDictionary<Guid, LotContext>>();

        if (lotContexts is not null)
        {
            var lotIdsByEntity = salesReturns
                .Where(x => x.Status == SalesReturnStatuses.Authorized)
                .SelectMany(salesReturn => LotIds(linesByReturn.GetValueOrDefault(salesReturn.Id, []))
                    .Select(lotId => (salesReturn.LegalEntityId, LotId: lotId)))
                .GroupBy(x => x.LegalEntityId)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(x => x.LotId).Distinct().ToList());

            foreach (var (entityId, lotIds) in lotIdsByEntity)
            {
                if (lotIds.Count == 0)
                {
                    continue;
                }

                contextsByEntity[entityId] = await lotContexts.GetMany(
                    lotIds,
                    entityId,
                    cancellationToken);
            }
        }

        return salesReturns
            .Select(salesReturn =>
            {
                var contexts = salesReturn.Status == SalesReturnStatuses.Authorized
                    ? contextsByEntity.GetValueOrDefault(salesReturn.LegalEntityId)
                    : null;
                return Map(
                    salesReturn,
                    linesByReturn.GetValueOrDefault(salesReturn.Id, []),
                    contexts ?? new Dictionary<Guid, LotContext>());
            })
            .ToList();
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

    private static async Task<IReadOnlyDictionary<Guid, LotContext>> LoadLotContextsAsync(
        SalesReturn salesReturn,
        IReadOnlyList<SalesReturnLine> lines,
        ILotContextReader? lotContexts,
        CancellationToken cancellationToken)
    {
        if (lotContexts is null || salesReturn.Status != SalesReturnStatuses.Authorized)
        {
            return new Dictionary<Guid, LotContext>();
        }

        var lotIds = LotIds(lines);

        if (lotIds.Count == 0)
        {
            return new Dictionary<Guid, LotContext>();
        }

        return await lotContexts.GetMany(
            lotIds,
            salesReturn.LegalEntityId,
            cancellationToken);
    }

    private static IReadOnlyList<Guid> LotIds(IEnumerable<SalesReturnLine> lines) =>
        lines
            .Where(x => x.LotId is not null)
            .Select(x => x.LotId!.Value)
            .Distinct()
            .ToList();

    private static SalesReturnView Map(
        SalesReturn salesReturn,
        IEnumerable<SalesReturnLine> lines,
        IReadOnlyDictionary<Guid, LotContext> contexts)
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
                        ? context.StockStatus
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
