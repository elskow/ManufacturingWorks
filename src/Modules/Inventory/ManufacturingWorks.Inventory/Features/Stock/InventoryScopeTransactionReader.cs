using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal sealed class InventoryScopeTransactionReader(InventoryDbContext database) : IOpenScopeTransactionReader
{
    public async Task<IReadOnlyList<OpenScopeDocument>> FindOpenAsync(
        Guid tenantId,
        ScopeType scopeType,
        Guid scopeId,
        CancellationToken cancellationToken)
    {
        var documents = new List<OpenScopeDocument>();

        if (scopeType == ScopeType.LegalEntity)
        {
            await AddLegalEntityDocumentsAsync(tenantId, scopeId, documents, cancellationToken);
            return documents;
        }

        if (scopeType == ScopeType.Warehouse)
        {
            await AddWarehouseDocumentsAsync(tenantId, scopeId, documents, cancellationToken);
            return documents;
        }

        if (scopeType == ScopeType.StorageLocation)
        {
            await AddStorageLocationDocumentsAsync(tenantId, scopeId, documents, cancellationToken);
        }

        return documents;
    }

    private async Task AddLegalEntityDocumentsAsync(
        Guid tenantId,
        Guid legalEntityId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var transfers = await database.StockTransfers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == "in_transit")
            .Select(x => new { x.Id, x.Reference, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(transfers.Select(x => Document("stock_transfer", x.Id, x.Reference, x.Status)));

        var adjustments = await database.StockAdjustments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == AdjustmentStatuses.PendingApproval)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(adjustments.Select(x => Document("stock_adjustment", x.Id, x.Number, x.Status)));

        var cycleCounts = await database.CycleCounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == AdjustmentStatuses.PendingApproval)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(cycleCounts.Select(x => Document("cycle_count", x.Id, x.Number, x.Status)));

        var reservations = await database.Reservations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ReleasedAt == null
                && x.ReleasedQuantity + x.ConsumedQuantity < x.Quantity)
            .Select(x => new { x.Id, x.IdempotencyKey })
            .ToListAsync(cancellationToken);
        documents.AddRange(reservations.Select(x => Document(
            "reservation",
            x.Id,
            string.IsNullOrWhiteSpace(x.IdempotencyKey) ? x.Id.ToString() : x.IdempotencyKey,
            "active")));
    }

    private async Task AddWarehouseDocumentsAsync(
        Guid tenantId,
        Guid warehouseId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var transfers = await database.StockTransfers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == "in_transit"
                && (x.FromWarehouseId == warehouseId || x.ToWarehouseId == warehouseId))
            .Select(x => new { x.Id, x.Reference, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(transfers.Select(x => Document("stock_transfer", x.Id, x.Reference, x.Status)));

        var adjustments = await database.StockAdjustments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == AdjustmentStatuses.PendingApproval
                && database.StockAdjustmentLines.Any(line =>
                    line.TenantId == tenantId
                    && line.AdjustmentId == x.Id
                    && line.WarehouseId == warehouseId))
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(adjustments.Select(x => Document("stock_adjustment", x.Id, x.Number, x.Status)));

        var cycleCounts = await database.CycleCounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == AdjustmentStatuses.PendingApproval
                && x.WarehouseId == warehouseId)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(cycleCounts.Select(x => Document("cycle_count", x.Id, x.Number, x.Status)));

        var reservations = await database.Reservations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouseId
                && x.ReleasedAt == null
                && x.ReleasedQuantity + x.ConsumedQuantity < x.Quantity)
            .Select(x => new { x.Id, x.IdempotencyKey })
            .ToListAsync(cancellationToken);
        documents.AddRange(reservations.Select(x => Document(
            "reservation",
            x.Id,
            string.IsNullOrWhiteSpace(x.IdempotencyKey) ? x.Id.ToString() : x.IdempotencyKey,
            "active")));

        var balances = await database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouseId
                && (x.Quantity != 0m || x.Reserved != 0m || x.Value != 0m))
            .Select(x => new { x.Id, x.StockStatus })
            .ToListAsync(cancellationToken);
        documents.AddRange(balances.Select(x => Document("stock_balance", x.Id, x.Id.ToString(), x.StockStatus)));
    }

    private async Task AddStorageLocationDocumentsAsync(
        Guid tenantId,
        Guid storageLocationId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var transfers = await database.StockTransfers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == "in_transit"
                && (x.FromStorageLocationId == storageLocationId || x.ToStorageLocationId == storageLocationId))
            .Select(x => new { x.Id, x.Reference, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(transfers.Select(x => Document("stock_transfer", x.Id, x.Reference, x.Status)));

        var adjustments = await database.StockAdjustments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == AdjustmentStatuses.PendingApproval
                && database.StockAdjustmentLines.Any(line =>
                    line.TenantId == tenantId
                    && line.AdjustmentId == x.Id
                    && line.StorageLocationId == storageLocationId))
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(adjustments.Select(x => Document("stock_adjustment", x.Id, x.Number, x.Status)));

        var cycleCounts = await database.CycleCounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == AdjustmentStatuses.PendingApproval
                && x.StorageLocationId == storageLocationId)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(cycleCounts.Select(x => Document("cycle_count", x.Id, x.Number, x.Status)));

        var reservations = await database.Reservations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.StorageLocationId == storageLocationId
                && x.ReleasedAt == null
                && x.ReleasedQuantity + x.ConsumedQuantity < x.Quantity)
            .Select(x => new { x.Id, x.IdempotencyKey })
            .ToListAsync(cancellationToken);
        documents.AddRange(reservations.Select(x => Document(
            "reservation",
            x.Id,
            string.IsNullOrWhiteSpace(x.IdempotencyKey) ? x.Id.ToString() : x.IdempotencyKey,
            "active")));

        var balances = await database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.StorageLocationId == storageLocationId
                && (x.Quantity != 0m || x.Reserved != 0m || x.Value != 0m))
            .Select(x => new { x.Id, x.StockStatus })
            .ToListAsync(cancellationToken);
        documents.AddRange(balances.Select(x => Document("stock_balance", x.Id, x.Id.ToString(), x.StockStatus)));
    }

    private static OpenScopeDocument Document(
        string documentType,
        Guid id,
        string documentNumber,
        string status) => new(
        "Inventory",
        documentType,
        id,
        string.IsNullOrWhiteSpace(documentNumber) ? id.ToString() : documentNumber,
        status);
}
