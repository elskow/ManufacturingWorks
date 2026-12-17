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

public sealed record SupplierInvoiceLineMatch(Guid ItemId, decimal Quantity, decimal? UnitPrice = null);

public sealed record SupplierInvoiceMatchRequest(
    Guid TenantId,
    Guid SupplierInvoiceId,
    string SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    IReadOnlyList<SupplierInvoiceLineMatch> Lines);

public interface IPurchaseOrderInvoicing
{
    Task RecordSupplierInvoice(SupplierInvoiceMatchRequest request, CancellationToken cancellationToken);
}
