using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class QualitySourceEventReader(
    InventoryDbContext database,
    IItemCatalog items,
    IHttpContextAccessor httpContextAccessor) : IQualitySourceEventReader
{
    private const int MaxEvents = 200;

    public async Task<IReadOnlyList<QualitySourceEvent>> List(
        Guid legalEntityId,
        Guid itemId,
        InspectionSourceType sourceType,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var (module, documentType) = SourceOf(sourceType);
        var rows = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ItemId == itemId
                && x.StockStatus == StockStatuses.QualityHold
                && x.Quantity > 0
                && x.SourceModule == module
                && x.SourceType == documentType)
            .OrderByDescending(x => x.PostedAt)
            .ThenByDescending(x => x.Id)
            .Take(MaxEvents)
            .ToListAsync(cancellationToken);

        return await MapAsync(tenantId, itemId, sourceType, rows, cancellationToken);
    }

    public async Task<QualitySourceEvent?> Find(
        Guid legalEntityId,
        Guid itemId,
        InspectionSourceType sourceType,
        Guid eventId,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var (module, documentType) = SourceOf(sourceType);
        var row = await database.StockLedgerEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.ItemId == itemId
                    && x.Id == eventId
                    && x.StockStatus == StockStatuses.QualityHold
                    && x.Quantity > 0
                    && x.SourceModule == module
                    && x.SourceType == documentType,
                cancellationToken);

        if (row is null)
        {
            return null;
        }

        var mapped = await MapAsync(tenantId, itemId, sourceType, [row], cancellationToken);
        return mapped.Count == 0 ? null : mapped[0];
    }

    private async Task<IReadOnlyList<QualitySourceEvent>> MapAsync(
        Guid tenantId,
        Guid itemId,
        InspectionSourceType sourceType,
        IReadOnlyList<StockLedgerEntry> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var item = await items.Get(tenantId, itemId, cancellationToken);
        var lotIds = rows
            .Where(x => x.LotId is not null)
            .Select(x => x.LotId!.Value)
            .Distinct()
            .ToArray();
        var lots = lotIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await database.Lots
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && lotIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);

        return rows
            .Select(row => new QualitySourceEvent(
                row.Id,
                sourceType,
                row.SourceId,
                row.DocumentNumber,
                row.ItemId,
                row.LotId,
                row.LotId is { } lotId ? lots.GetValueOrDefault(lotId) : null,
                row.Quantity,
                item.BaseUom,
                row.PostedAt))
            .ToList();
    }

    private static (string Module, string DocumentType) SourceOf(InspectionSourceType sourceType) => sourceType switch
    {
        InspectionSourceType.GoodsReceipt => ("Procurement", "goods_receipt"),
        InspectionSourceType.ProductionOutput => ("Manufacturing", "production_order"),
        InspectionSourceType.SalesReturn => ("Sales", "sales_return"),
        _ => throw new Rejection(
            RejectionCodes.QUALITY_SOURCE_INVALID,
            "The source type is not supported.",
            new Dictionary<string, string> { ["sourceType"] = sourceType.ToString() }),
    };
}
