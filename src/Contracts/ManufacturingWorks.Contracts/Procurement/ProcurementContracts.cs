namespace ManufacturingWorks.Contracts.Procurement;

public sealed record MatchLineResult(
    Guid Id,
    Guid? SupplierInvoiceLineId,
    Guid? PurchaseOrderLineId,
    Guid ItemId,
    string Uom,
    string Status,
    decimal OrderedQuantity,
    decimal ReceivedQuantity,
    decimal InvoicedQuantity,
    decimal InvoiceUnitPrice,
    decimal OrderUnitPrice,
    decimal QuantityVariance,
    Money PriceVariance,
    Money AmountVariance,
    bool WithinTolerance,
    string? OverrideReason,
    Guid? OverrideActorUserId,
    DateTimeOffset? OverriddenAt);

public sealed record MatchResult(
    Guid Id,
    Guid SupplierInvoiceId,
    string SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    string Currency,
    string Status,
    DateTimeOffset ComparedAt,
    IReadOnlyList<MatchLineResult> Lines);

public sealed record SupplierInvoiceLineMatch(
    Guid ItemId,
    decimal Quantity,
    decimal? UnitPrice = null,
    string? Uom = null,
    Guid? SupplierInvoiceLineId = null);

public sealed record SupplierInvoiceMatchRequest(
    Guid TenantId,
    Guid SupplierInvoiceId,
    string SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid SupplierId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    IReadOnlyList<SupplierInvoiceLineMatch> Lines,
    string Currency = "",
    DateOnly? EffectiveDate = null);

public sealed record MatchExceptionClearLine(Guid LineId, string Reason);

public interface IProcurementMatching
{
    Task<MatchResult> Evaluate(SupplierInvoiceMatchRequest request, CancellationToken cancellationToken);

    Task<MatchResult?> GetMatchResult(Guid tenantId, Guid supplierInvoiceId, CancellationToken cancellationToken);

    Task<MatchResult> ClearExceptions(
        Guid tenantId,
        Guid supplierInvoiceId,
        IReadOnlyList<MatchExceptionClearLine> lines,
        Guid actorUserId,
        CancellationToken cancellationToken);
}

public interface IPurchaseOrderInvoicing
{
    Task RecordSupplierInvoice(SupplierInvoiceMatchRequest request, CancellationToken cancellationToken);
}

public interface IOpenPurchaseOrderLineReader
{
    Task<bool> HasOpenLines(Guid tenantId, Guid itemId, CancellationToken cancellationToken);
}

public sealed record PurchaseOrderReference(
    Guid PurchaseOrderId,
    Guid SupplierId,
    Guid LegalEntityId,
    string DocumentNumber);

public interface IPurchaseOrderReferenceReader
{
    Task<PurchaseOrderReference?> FindByPurchaseOrder(
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken);

    Task<PurchaseOrderReference?> FindByGoodsReceipt(
        Guid tenantId,
        Guid goodsReceiptId,
        CancellationToken cancellationToken);
}

public sealed record ProcurementSupplyLine(
    Guid PurchaseOrderId,
    string DocumentNumber,
    Guid PurchaseOrderLineId,
    Guid ItemId,
    decimal Quantity,
    string Uom,
    DateOnly PromisedDate);

public interface IProcurementSupplyReader
{
    Task<IReadOnlyList<ProcurementSupplyLine>> ReadSupply(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly horizonStart,
        DateOnly horizonEnd,
        CancellationToken cancellationToken);
}

public sealed record PlannedPurchaseSuggestion(
    Guid PlannedOrderId,
    Guid ItemId,
    decimal Quantity,
    string Uom,
    DateOnly NeedDate,
    string? PeggedDemandDocument,
    string IdempotencyKey);

public sealed record PurchaseSuggestionRequest(
    Guid TenantId,
    Guid LegalEntityId,
    Guid RequestedByUserId,
    Guid MaterialPlanId,
    string PlanningRunKey,
    IReadOnlyList<PlannedPurchaseSuggestion> Suggestions);

public sealed record PurchaseSuggestionResult(
    Guid PlannedOrderId,
    Guid RequisitionId,
    string DocumentNumber);

public interface IPurchaseRequisitionSuggester
{
    Task<IReadOnlyList<PurchaseSuggestionResult>> Suggest(
        PurchaseSuggestionRequest request,
        CancellationToken cancellationToken);
}
