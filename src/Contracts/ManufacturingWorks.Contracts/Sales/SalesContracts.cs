namespace ManufacturingWorks.Contracts.Sales;

public interface ISalesOrderCommitmentReader
{
    Task<decimal> GetConfirmedCommitment(
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken);
}

public interface IOpenSalesOrderLineReader
{
    Task<bool> HasOpenLines(Guid tenantId, Guid itemId, CancellationToken cancellationToken);
}

public sealed record SalesDemandLine(
    Guid SalesOrderId,
    string DocumentNumber,
    Guid SalesOrderLineId,
    Guid ItemId,
    decimal Quantity,
    string Uom,
    DateOnly RequiredDate);

public interface ISalesDemandReader
{
    Task<IReadOnlyList<SalesDemandLine>> ReadDemand(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly horizonStart,
        DateOnly horizonEnd,
        CancellationToken cancellationToken);
}
