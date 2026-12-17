namespace ManufacturingWorks.Contracts.Manufacturing;

public interface IWipControlFactsReader
{
    Task<decimal> GetWipValue(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset periodEndExclusive,
        CancellationToken cancellationToken);
}
