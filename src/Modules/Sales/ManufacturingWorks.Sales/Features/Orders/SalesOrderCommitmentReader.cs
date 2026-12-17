using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

public sealed class SalesOrderCommitmentReader(SalesDbContext database) : ISalesOrderCommitmentReader
{
    private static readonly string[] OpenStatuses =
    [
        SalesOrderStatuses.Confirmed,
        SalesOrderStatuses.PartiallyReserved,
        SalesOrderStatuses.Reserved,
        SalesOrderStatuses.PartiallyDelivered,
        SalesOrderStatuses.Delivered,
        SalesOrderStatuses.PartiallyInvoiced,
    ];

    public async Task<decimal> GetConfirmedCommitment(
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var open = await (
            from line in database.SalesOrderLines.AsNoTracking()
            join order in database.SalesOrders.AsNoTracking()
                on line.SalesOrderId equals order.Id
            where line.TenantId == tenantId
                && order.TenantId == tenantId
                && order.LegalEntityId == legalEntityId
                && order.CustomerId == customerId
                && OpenStatuses.Contains(order.Status)
            select line.LineAmount - line.InvoicedAmount)
            .SumAsync(cancellationToken);

        return Amounts.RoundMoney(Math.Max(0m, open));
    }
}
