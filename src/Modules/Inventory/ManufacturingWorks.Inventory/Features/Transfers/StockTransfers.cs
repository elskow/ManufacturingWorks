using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal sealed record TransferDocument(StockTransfer Header, StockTransferLine Line);

internal static partial class StockTransfers
{
    internal const string CreateKind = "stock_transfer";
    internal const string ReceiveKind = "stock_transfer_receipt";

    internal static async Task<TransferDocument> LoadAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid transferId,
        CancellationToken cancellationToken)
    {
        var header = await database.StockTransfers
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == transferId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No stock transfer matches the identifier.");

        var line = await database.StockTransferLines
            .AsNoTracking()
            .FirstAsync(x => x.TenantId == tenantId && x.TransferId == transferId, cancellationToken);

        return new TransferDocument(header, line);
    }

    internal static StockTransferView View(TransferDocument document) => new(
        document.Header.Id,
        document.Header.Reference,
        document.Header.LegalEntityId,
        document.Line.ItemId,
        document.Line.LotId,
        document.Line.SerialId,
        Format.Quantity(document.Line.Quantity, document.Line.Uom),
        "available",
        document.Header.FromWarehouseId,
        document.Header.FromStorageLocationId,
        document.Header.ToWarehouseId,
        document.Header.ToStorageLocationId,
        document.Header.IssuedAt,
        document.Header.ReceivedAt,
        document.Line.IssuePostingId,
        document.Line.ReceiptPostingId,
        document.Header.Version,
        document.Line.FromOwnership,
        document.Line.FromOwnerPartyId,
        document.Line.ToOwnership,
        document.Line.ToOwnerPartyId);

    private static StockLedgerEntry Entry(
        Guid tenantId,
        Guid legalEntityId,
        Guid postingId,
        Guid transferId,
        string reference,
        Guid itemId,
        Guid warehouseId,
        Guid storageLocationId,
        Guid? lotId,
        Guid? serialId,
        string status,
        decimal quantity,
        decimal unitCost,
        decimal value,
        string currency,
        Guid actorUserId,
        Guid eventId,
        string correlationId,
        DateTimeOffset now,
        string ownership = StockOwnership.Owned,
        Guid? ownerPartyId = null,
        Guid? entryId = null) => new()
    {
        Id = entryId ?? Guid.NewGuid(),
        TenantId = tenantId,
        LegalEntityId = legalEntityId,
        PostingId = postingId,
        ItemId = itemId,
        WarehouseId = warehouseId,
        StorageLocationId = storageLocationId,
        LotId = lotId,
        SerialId = serialId,
        StockStatus = status,
        Quantity = quantity,
        UnitCost = unitCost,
        Value = value,
        Currency = currency,
        SourceModule = "Inventory",
        SourceType = "stock_transfer",
        SourceId = transferId,
        DocumentNumber = reference,
        ActorUserId = actorUserId,
        EventId = eventId,
        CorrelationId = correlationId,
        PostedAt = now,
        Ownership = ownership,
        OwnerPartyId = ownerPartyId,
    };
}
