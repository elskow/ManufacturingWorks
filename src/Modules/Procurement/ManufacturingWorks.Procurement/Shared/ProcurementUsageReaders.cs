using ManufacturingWorks.Contracts.MasterData;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class ProcurementUomUsageReader(ProcurementDbContext database) : IUomUsageReader
{
    private static readonly string[] OpenOrderStatuses =
    [
        PurchaseOrderStatuses.Draft,
        PurchaseOrderStatuses.Submitted,
        PurchaseOrderStatuses.PendingApproval,
        PurchaseOrderStatuses.Approved,
        PurchaseOrderStatuses.Issued,
        PurchaseOrderStatuses.PartiallyReceived,
        PurchaseOrderStatuses.FullyReceived,
    ];

    private static readonly string[] OpenRequisitionStatuses =
    [
        PurchaseRequisitionStatuses.Draft,
        PurchaseRequisitionStatuses.Submitted,
        PurchaseRequisitionStatuses.Approved,
    ];

    public async Task<bool> HasActiveDocumentLinesAsync(
        Guid tenantId,
        string uomCode,
        CancellationToken cancellationToken)
    {
        var normalized = uomCode.Trim().ToUpperInvariant();

        var purchaseOrderLines = await (from line in database.PurchaseOrderLines.AsNoTracking()
                                        join order in database.PurchaseOrders.AsNoTracking() on line.PurchaseOrderId equals order.Id
                                        where line.TenantId == tenantId
                                            && order.TenantId == tenantId
                                            && line.Uom == normalized
                                            && OpenOrderStatuses.Contains(order.Status)
                                        select line.Id).AnyAsync(cancellationToken);

        if (purchaseOrderLines)
        {
            return true;
        }

        var requisitionLines = await (from line in database.PurchaseRequisitionLines.AsNoTracking()
                                      join requisition in database.PurchaseRequisitions.AsNoTracking() on line.PurchaseRequisitionId equals requisition.Id
                                      where line.TenantId == tenantId
                                          && requisition.TenantId == tenantId
                                          && line.Uom == normalized
                                          && OpenRequisitionStatuses.Contains(requisition.Status)
                                      select line.Id).AnyAsync(cancellationToken);

        if (requisitionLines)
        {
            return true;
        }

        var rfqLines = await (from line in database.RfqLines.AsNoTracking()
                              join rfq in database.Rfqs.AsNoTracking() on line.RfqId equals rfq.Id
                              where line.TenantId == tenantId
                                  && rfq.TenantId == tenantId
                                  && line.Uom == normalized
                                  && rfq.Status == RfqStatuses.Issued
                              select line.Id).AnyAsync(cancellationToken);

        if (rfqLines)
        {
            return true;
        }

        var returnLines = await (from line in database.PurchaseReturnLines.AsNoTracking()
                                 join purchaseReturn in database.PurchaseReturns.AsNoTracking() on line.PurchaseReturnId equals purchaseReturn.Id
                                 where line.TenantId == tenantId
                                     && purchaseReturn.TenantId == tenantId
                                     && line.Uom == normalized
                                     && purchaseReturn.Status == PurchaseReturnStatuses.Draft
                                 select line.Id).AnyAsync(cancellationToken);

        if (returnLines)
        {
            return true;
        }

        return await (from line in database.GoodsReceiptLines.AsNoTracking()
                      join receipt in database.GoodsReceipts.AsNoTracking() on line.GoodsReceiptId equals receipt.Id
                      where line.TenantId == tenantId
                          && receipt.TenantId == tenantId
                          && line.Uom == normalized
                          && receipt.Status == GoodsReceiptStatuses.Open
                      select line.Id).AnyAsync(cancellationToken);
    }
}

public sealed class ProcurementBusinessPartnerUsageReader(ProcurementDbContext database) : IBusinessPartnerUsageReader
{
    private static readonly string[] OpenOrderStatuses =
    [
        PurchaseOrderStatuses.Draft,
        PurchaseOrderStatuses.Submitted,
        PurchaseOrderStatuses.PendingApproval,
        PurchaseOrderStatuses.Approved,
        PurchaseOrderStatuses.Issued,
        PurchaseOrderStatuses.PartiallyReceived,
        PurchaseOrderStatuses.FullyReceived,
    ];

    public async Task<bool> HasOpenOrActiveDocumentsAsync(
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        var purchaseOrders = await database.PurchaseOrders
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.SupplierId == partnerId
                    && OpenOrderStatuses.Contains(x.Status),
                cancellationToken);

        if (purchaseOrders)
        {
            return true;
        }

        var returns = await (from purchaseReturn in database.PurchaseReturns.AsNoTracking()
                             join order in database.PurchaseOrders.AsNoTracking() on purchaseReturn.PurchaseOrderId equals order.Id
                             where purchaseReturn.TenantId == tenantId
                                 && order.TenantId == tenantId
                                 && order.SupplierId == partnerId
                                 && purchaseReturn.Status == PurchaseReturnStatuses.Draft
                             select purchaseReturn.Id).AnyAsync(cancellationToken);

        if (returns)
        {
            return true;
        }

        return await (from quotation in database.SupplierQuotations.AsNoTracking()
                      where quotation.TenantId == tenantId
                          && quotation.SupplierId == partnerId
                          && quotation.Status != "rejected"
                      select quotation.Id).AnyAsync(cancellationToken);
    }
}
