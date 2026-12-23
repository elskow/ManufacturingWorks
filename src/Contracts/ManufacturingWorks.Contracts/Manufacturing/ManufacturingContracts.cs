namespace ManufacturingWorks.Contracts.Manufacturing;

public interface IWipControlFactsReader
{
    Task<decimal> GetWipValue(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset periodEndExclusive,
        CancellationToken cancellationToken);
}

public sealed record CreateReworkProductionOrderRequest(
    Guid LegalEntityId,
    Guid OutputItemId,
    decimal Quantity,
    string Uom,
    DateOnly PlannedStart,
    DateOnly PlannedFinish,
    Guid? FacilityId,
    Guid? NonconformanceId,
    string NonconformanceNumber,
    string? Reason,
    string? IdempotencyKey = null);

public sealed record ReworkProductionOrderResult(
    Guid Id,
    string OrderNumber);

public interface IReworkProductionOrderCreator
{
    Task<ReworkProductionOrderResult> CreateAsync(
        CreateReworkProductionOrderRequest request,
        CancellationToken cancellationToken);
}
