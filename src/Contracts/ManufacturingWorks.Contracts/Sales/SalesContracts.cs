namespace ManufacturingWorks.Contracts.Sales;

public interface ISalesOrderCommitmentReader
{
    Task<decimal> GetConfirmedCommitment(
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken);
}
