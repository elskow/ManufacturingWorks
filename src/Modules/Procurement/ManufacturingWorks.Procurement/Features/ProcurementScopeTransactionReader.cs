using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal sealed class ProcurementScopeTransactionReader(
    ProcurementDbContext database,
    IWarehouseDirectory warehouseDirectory) : IOpenScopeTransactionReader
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
        var requisitions = await database.PurchaseRequisitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && (x.Status == PurchaseRequisitionStatuses.Draft
                    || x.Status == PurchaseRequisitionStatuses.Submitted
                    || x.Status == PurchaseRequisitionStatuses.Rejected))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(requisitions.Select(x => Document("purchase_requisition", x.Id, x.DocumentNumber, x.Status)));

        var orders = await database.PurchaseOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != PurchaseOrderStatuses.Closed
                && x.Status != PurchaseOrderStatuses.Cancelled)
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(orders.Select(x => Document("purchase_order", x.Id, x.DocumentNumber, x.Status)));

        var receipts = await database.GoodsReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == GoodsReceiptStatuses.Open)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(receipts.Select(x => Document("goods_receipt", x.Id, x.Number, x.Status)));

        var returns = await database.PurchaseReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == PurchaseReturnStatuses.Draft)
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(returns.Select(x => Document("purchase_return", x.Id, x.DocumentNumber, x.Status)));
    }

    private async Task AddWarehouseDocumentsAsync(
        Guid tenantId,
        Guid warehouseId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var receipts = await database.GoodsReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouseId
                && x.Status == GoodsReceiptStatuses.Open)
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(receipts.Select(x => Document("goods_receipt", x.Id, x.Number, x.Status)));

        var returnLocations = await database.PurchaseReturnLines
            .AsNoTracking()
            .Where(line => line.TenantId == tenantId
                && database.PurchaseReturns.Any(header =>
                    header.TenantId == tenantId
                    && header.Id == line.PurchaseReturnId
                    && header.Status == PurchaseReturnStatuses.Draft))
            .Select(line => new { line.PurchaseReturnId, line.StorageLocationId })
            .ToListAsync(cancellationToken);

        var matchingReturnIds = new HashSet<Guid>();

        foreach (var line in returnLocations)
        {
            if (matchingReturnIds.Contains(line.PurchaseReturnId))
            {
                continue;
            }

            var location = await warehouseDirectory.FindLocation(line.StorageLocationId, cancellationToken);

            if (location?.WarehouseId == warehouseId)
            {
                matchingReturnIds.Add(line.PurchaseReturnId);
            }
        }

        if (matchingReturnIds.Count > 0)
        {
            var returns = await database.PurchaseReturns
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && matchingReturnIds.Contains(x.Id)
                    && x.Status == PurchaseReturnStatuses.Draft)
                .Select(x => new { x.Id, x.DocumentNumber, x.Status })
                .ToListAsync(cancellationToken);
            documents.AddRange(returns.Select(x => Document("purchase_return", x.Id, x.DocumentNumber, x.Status)));
        }
    }

    private async Task AddStorageLocationDocumentsAsync(
        Guid tenantId,
        Guid storageLocationId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var receipts = await database.GoodsReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == GoodsReceiptStatuses.Open
                && (x.StorageLocationId == storageLocationId
                    || database.GoodsReceiptLines.Any(line =>
                        line.TenantId == tenantId
                        && line.GoodsReceiptId == x.Id
                        && line.StorageLocationId == storageLocationId)))
            .Select(x => new { x.Id, x.Number, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(receipts.Select(x => Document("goods_receipt", x.Id, x.Number, x.Status)));

        var returns = await database.PurchaseReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == PurchaseReturnStatuses.Draft
                && database.PurchaseReturnLines.Any(line =>
                    line.TenantId == tenantId
                    && line.PurchaseReturnId == x.Id
                    && line.StorageLocationId == storageLocationId))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(returns.Select(x => Document("purchase_return", x.Id, x.DocumentNumber, x.Status)));
    }

    private static OpenScopeDocument Document(string documentType, Guid id, string documentNumber, string status) => new(
        "Procurement",
        documentType,
        id,
        string.IsNullOrWhiteSpace(documentNumber) ? id.ToString() : documentNumber,
        status);
}
