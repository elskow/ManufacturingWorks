using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal sealed class SalesScopeTransactionReader(SalesDbContext database) : IOpenScopeTransactionReader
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
        var orders = await database.SalesOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != SalesOrderStatuses.Completed
                && x.Status != SalesOrderStatuses.Cancelled
                && x.Status != SalesOrderStatuses.Rejected)
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(orders.Select(x => Document("sales_order", x.Id, x.DocumentNumber, x.Status)));

        var deliveries = await database.DeliveryRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && (x.Status == DeliveryRequestStatuses.Open
                    || x.Status == DeliveryRequestStatuses.PackedReady
                    || x.Status == DeliveryRequestStatuses.Packed))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(deliveries.Select(x => Document("delivery_request", x.Id, x.DocumentNumber, x.Status)));

        var returns = await database.SalesReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == SalesReturnStatuses.Draft)
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(returns.Select(x => Document("sales_return", x.Id, x.DocumentNumber, x.Status)));

        var invoices = await database.CustomerInvoiceRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != CustomerInvoiceRequestStatuses.Posted)
            .Select(x => new { x.Id, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(invoices.Select(x => Document("customer_invoice_request", x.Id, x.Id.ToString(), x.Status)));
    }

    private async Task AddWarehouseDocumentsAsync(
        Guid tenantId,
        Guid warehouseId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var orders = await database.SalesOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status != SalesOrderStatuses.Completed
                && x.Status != SalesOrderStatuses.Cancelled
                && x.Status != SalesOrderStatuses.Rejected
                && database.SalesOrderLines.Any(line =>
                    line.TenantId == tenantId
                    && line.SalesOrderId == x.Id
                    && line.WarehouseId == warehouseId))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(orders.Select(x => Document("sales_order", x.Id, x.DocumentNumber, x.Status)));

        var deliveries = await database.DeliveryRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WarehouseId == warehouseId
                && (x.Status == DeliveryRequestStatuses.Open
                    || x.Status == DeliveryRequestStatuses.PackedReady
                    || x.Status == DeliveryRequestStatuses.Packed))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(deliveries.Select(x => Document("delivery_request", x.Id, x.DocumentNumber, x.Status)));

        var returns = await database.SalesReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == SalesReturnStatuses.Draft
                && database.SalesReturnLines.Any(line =>
                    line.TenantId == tenantId
                    && line.SalesReturnId == x.Id
                    && line.WarehouseId == warehouseId))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(returns.Select(x => Document("sales_return", x.Id, x.DocumentNumber, x.Status)));
    }

    private async Task AddStorageLocationDocumentsAsync(
        Guid tenantId,
        Guid storageLocationId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var orders = await database.SalesOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status != SalesOrderStatuses.Completed
                && x.Status != SalesOrderStatuses.Cancelled
                && x.Status != SalesOrderStatuses.Rejected
                && database.SalesOrderLines.Any(line =>
                    line.TenantId == tenantId
                    && line.SalesOrderId == x.Id
                    && line.StorageLocationId == storageLocationId))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(orders.Select(x => Document("sales_order", x.Id, x.DocumentNumber, x.Status)));

        var deliveries = await database.DeliveryRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && (x.Status == DeliveryRequestStatuses.Open
                    || x.Status == DeliveryRequestStatuses.PackedReady
                    || x.Status == DeliveryRequestStatuses.Packed)
                && database.DeliveryRequestLines.Any(line =>
                    line.TenantId == tenantId
                    && line.DeliveryRequestId == x.Id
                    && line.StorageLocationId == storageLocationId))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(deliveries.Select(x => Document("delivery_request", x.Id, x.DocumentNumber, x.Status)));

        var returns = await database.SalesReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.Status == SalesReturnStatuses.Draft
                && database.SalesReturnLines.Any(line =>
                    line.TenantId == tenantId
                    && line.SalesReturnId == x.Id
                    && line.StorageLocationId == storageLocationId))
            .Select(x => new { x.Id, x.DocumentNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(returns.Select(x => Document("sales_return", x.Id, x.DocumentNumber, x.Status)));
    }

    private static OpenScopeDocument Document(string documentType, Guid id, string documentNumber, string status) => new(
        "Sales",
        documentType,
        id,
        string.IsNullOrWhiteSpace(documentNumber) ? id.ToString() : documentNumber,
        status);
}
