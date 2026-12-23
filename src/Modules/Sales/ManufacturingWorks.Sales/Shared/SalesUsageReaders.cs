using ManufacturingWorks.Contracts.MasterData;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

public sealed class SalesUomUsageReader(SalesDbContext database) : IUomUsageReader
{
    private static readonly string[] ActiveOrderStatuses =
    [
        SalesOrderStatuses.Draft,
        SalesOrderStatuses.Confirmed,
        SalesOrderStatuses.PartiallyReserved,
        SalesOrderStatuses.Reserved,
        SalesOrderStatuses.PartiallyDelivered,
        SalesOrderStatuses.Delivered,
        SalesOrderStatuses.PartiallyInvoiced,
        SalesOrderStatuses.Invoiced,
    ];

    private static readonly string[] ActiveQuotationStatuses =
    [
        QuotationStatuses.Draft,
        QuotationStatuses.Confirmed,
    ];

    private static readonly string[] ActiveReturnStatuses =
    [
        SalesReturnStatuses.Draft,
        SalesReturnStatuses.Authorized,
    ];

    public async Task<bool> HasActiveDocumentLinesAsync(
        Guid tenantId,
        string uomCode,
        CancellationToken cancellationToken)
    {
        var normalized = uomCode.Trim().ToUpperInvariant();

        var quotationLines = await (from line in database.QuotationRevisionLines.AsNoTracking()
                                    join revision in database.QuotationRevisions.AsNoTracking() on line.RevisionId equals revision.Id
                                    join quotation in database.Quotations.AsNoTracking() on revision.QuotationId equals quotation.Id
                                    where line.TenantId == tenantId
                                        && revision.TenantId == tenantId
                                        && quotation.TenantId == tenantId
                                        && quotation.CurrentRevisionId == revision.Id
                                        && line.Uom == normalized
                                        && ActiveQuotationStatuses.Contains(quotation.Status)
                                    select line.Id).AnyAsync(cancellationToken);

        if (quotationLines)
        {
            return true;
        }

        var orderLines = await (from line in database.SalesOrderLines.AsNoTracking()
                                join order in database.SalesOrders.AsNoTracking() on line.SalesOrderId equals order.Id
                                where line.TenantId == tenantId
                                    && order.TenantId == tenantId
                                    && line.Uom == normalized
                                    && ActiveOrderStatuses.Contains(order.Status)
                                select line.Id).AnyAsync(cancellationToken);

        if (orderLines)
        {
            return true;
        }

        var deliveryLines = await (from line in database.DeliveryRequestLines.AsNoTracking()
                                   join delivery in database.DeliveryRequests.AsNoTracking() on line.DeliveryRequestId equals delivery.Id
                                   where line.TenantId == tenantId
                                       && delivery.TenantId == tenantId
                                       && line.Uom == normalized
                                       && (delivery.Status == DeliveryRequestStatuses.Open
                                           || delivery.Status == DeliveryRequestStatuses.PackedReady
                                           || delivery.Status == DeliveryRequestStatuses.Packed
                                           || delivery.Status == DeliveryRequestStatuses.Confirmed
                                           || delivery.Status == DeliveryRequestStatuses.Delivered)
                                   select line.Id).AnyAsync(cancellationToken);

        if (deliveryLines)
        {
            return true;
        }

        var returnLines = await (from line in database.SalesReturnLines.AsNoTracking()
                                 join salesReturn in database.SalesReturns.AsNoTracking() on line.SalesReturnId equals salesReturn.Id
                                 where line.TenantId == tenantId
                                     && salesReturn.TenantId == tenantId
                                     && line.Uom == normalized
                                     && ActiveReturnStatuses.Contains(salesReturn.Status)
                                 select line.Id).AnyAsync(cancellationToken);

        if (returnLines)
        {
            return true;
        }

        return await (from line in database.CustomerInvoiceRequestLines.AsNoTracking()
                      join request in database.CustomerInvoiceRequests.AsNoTracking() on line.CustomerInvoiceRequestId equals request.Id
                      where line.TenantId == tenantId
                          && request.TenantId == tenantId
                          && line.Uom == normalized
                          && request.Status == CustomerInvoiceRequestStatuses.Requested
                      select line.Id).AnyAsync(cancellationToken);
    }
}

public sealed class SalesBusinessPartnerUsageReader(SalesDbContext database) : IBusinessPartnerUsageReader
{
    private static readonly string[] ActiveOrderStatuses =
    [
        SalesOrderStatuses.Draft,
        SalesOrderStatuses.Confirmed,
        SalesOrderStatuses.PartiallyReserved,
        SalesOrderStatuses.Reserved,
        SalesOrderStatuses.PartiallyDelivered,
        SalesOrderStatuses.Delivered,
        SalesOrderStatuses.PartiallyInvoiced,
        SalesOrderStatuses.Invoiced,
    ];

    private static readonly string[] ActiveQuotationStatuses =
    [
        QuotationStatuses.Draft,
        QuotationStatuses.Confirmed,
    ];

    private static readonly string[] ActiveReturnStatuses =
    [
        SalesReturnStatuses.Draft,
        SalesReturnStatuses.Authorized,
    ];

    public async Task<bool> HasOpenOrActiveDocumentsAsync(
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        var quotations = await database.Quotations
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.CustomerId == partnerId
                    && ActiveQuotationStatuses.Contains(x.Status),
                cancellationToken);

        if (quotations)
        {
            return true;
        }

        var orders = await database.SalesOrders
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.CustomerId == partnerId
                    && ActiveOrderStatuses.Contains(x.Status),
                cancellationToken);

        if (orders)
        {
            return true;
        }

        var returns = await database.SalesReturns
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.CustomerId == partnerId
                    && ActiveReturnStatuses.Contains(x.Status),
                cancellationToken);

        if (returns)
        {
            return true;
        }

        return await database.CustomerInvoiceRequests
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.CustomerId == partnerId
                    && x.Status == CustomerInvoiceRequestStatuses.Requested,
                cancellationToken);
    }
}
