using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class GoodsReceiptQueries
{
    internal static Task<GoodsReceipt?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid goodsReceiptId,
        CancellationToken cancellationToken) =>
        database.GoodsReceipts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == goodsReceiptId,
                cancellationToken);

    internal static Task<List<GoodsReceiptLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid goodsReceiptId,
        CancellationToken cancellationToken) =>
        database.GoodsReceiptLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.GoodsReceiptId == goodsReceiptId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static GoodsReceiptView View(GoodsReceipt receipt, IEnumerable<GoodsReceiptLine> lines) => new(
        receipt.Id,
        receipt.Number,
        receipt.LegalEntityId,
        receipt.PurchaseOrderId,
        receipt.WarehouseId,
        receipt.StorageLocationId,
        receipt.ReceivedAt,
        receipt.ActorUserId,
        receipt.StockPostingId,
        receipt.Status,
        receipt.PostedAt,
        receipt.CreatedAt,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new GoodsReceiptLineView(
                line.Id,
                line.LineNumber,
                line.PurchaseOrderLineId,
                line.ItemId,
                line.LotId,
                line.SerialIds,
                Format.Quantity(line.Quantity, line.Uom),
                Format.Quantity(line.RejectedQuantity, line.Uom),
                Format.Money(line.UnitCost, line.Currency),
                line.StorageLocationId,
                Format.Money(line.LandedCostAmount, line.Currency),
                line.Ownership,
                line.OwnerPartyId))
            .ToList());

    internal static async Task<GoodsReceiptView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid goodsReceiptId,
        CancellationToken cancellationToken)
    {
        var receipt = await FindAsync(database, tenantId, goodsReceiptId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No goods receipt matches the identifier.");

        var lines = await LinesAsync(database, tenantId, goodsReceiptId, cancellationToken);
        return View(receipt, lines);
    }
}
