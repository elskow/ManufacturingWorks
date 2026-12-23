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

public sealed record ShipmentSummary(
    Guid Id,
    Guid TenantId,
    Guid LegalEntityId,
    Guid DeliveryRequestId,
    Guid SalesOrderId,
    string ShipmentNumber,
    string Status,
    string Carrier,
    string? TrackingNumber,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? EstimatedDeliveryAt,
    DateTimeOffset? DeliveredAt,
    string? RecipientName,
    DateTimeOffset? ReceivedAt);

public interface IShipmentReader
{
    Task<IReadOnlyList<ShipmentSummary>> ReadShipments(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset? shippedFrom,
        DateTimeOffset? shippedTo,
        CancellationToken cancellationToken);
}
