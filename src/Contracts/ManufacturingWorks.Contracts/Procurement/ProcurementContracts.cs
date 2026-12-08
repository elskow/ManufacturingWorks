namespace ManufacturingWorks.Contracts.Procurement;

public sealed record MatchLineResult(
    Guid PurchaseOrderLineId,
    decimal OrderedQuantity,
    decimal ReceivedQuantity,
    decimal InvoicedQuantity,
    decimal QuantityVariance,
    Money PriceVariance,
    Money AmountVariance,
    bool WithinTolerance);

public sealed record MatchResult(
    Guid PurchaseOrderId,
    string Status,
    IReadOnlyList<MatchLineResult> Lines);

public interface IMatchResultReader
{
    Task<MatchResult> Get(Guid purchaseOrderId, CancellationToken cancellationToken);
}
