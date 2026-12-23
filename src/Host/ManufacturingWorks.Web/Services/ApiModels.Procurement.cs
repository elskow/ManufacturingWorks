using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;

public sealed record Department(Guid Id, int Version, Guid LegalEntityId, Guid? FacilityId, string Code, string Name, string? CostCenterCode, string Status, DateTimeOffset CreatedAt);

public sealed record PurchaseRequisition(Guid Id, int Version, string DocumentNumber, Guid LegalEntityId, Guid? DepartmentId, Guid RequesterId, string Status, DateOnly RequiredDate, string Source, string? PeggedDemandRef, MoneyValue EstimatedTotal, Guid? ApprovalInstanceId, int ApprovalInstanceNumber, string? RejectionReason, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<PurchaseRequisitionLine> Lines);

public sealed record PurchaseRequisitionLine(Guid Id, int LineNumber, Guid ItemId, QuantityValue Quantity, MoneyValue EstimatedUnitPrice, DateOnly NeedDate, string? PeggedDemandRef);

public sealed record PurchaseOrder(Guid Id, int Version, string DocumentNumber, string Status, Guid LegalEntityId, Guid SupplierId, string Currency, PurchaseOrderSource Source, string? PaymentTermsCode, DateOnly PromisedDate, MoneyValue OrderedTotal, Guid? ApprovalInstanceId, int ApprovalInstanceNumber, string? RejectionReason, DateTimeOffset? IssuedAt, DateTimeOffset? ClosedAt, Guid CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<PurchaseOrderLine> Lines, Guid? CounterpartLegalEntityId, Guid? IntercompanySalesOrderId, string? CloseReason = null);

public sealed record PurchaseOrderSource(string Type, Guid DocumentId, string? DocumentNumber);

public sealed record PurchaseOrderLine(Guid Id, int LineNumber, Guid ItemId, string Uom, string TaxCode, QuantityValue OrderedQuantity, QuantityValue ReceivedQuantity, QuantityValue InvoicedQuantity, QuantityValue CancelledQuantity, QuantityValue WaivedQuantity, QuantityValue RemainingQuantity, MoneyValue UnitPrice, string PriceSource, Guid? PriceReferenceId, DateOnly PromisedDate);

public sealed record PurchaseOrderVersion(int Version, string Status, string? Reason, Guid ActorUserId, DateTimeOffset CreatedAt, IReadOnlyList<PurchaseOrderLine> Lines);

public sealed record PurchaseOrderVersionHistory(Guid PurchaseOrderId, string DocumentNumber, IReadOnlyList<PurchaseOrderVersion> Versions);

public sealed record GoodsReceipt(Guid Id, string Number, Guid LegalEntityId, Guid PurchaseOrderId, Guid WarehouseId, Guid? StorageLocationId, DateTimeOffset ReceivedAt, Guid ActorUserId, Guid? StockPostingId, string Status, DateTimeOffset? PostedAt, DateTimeOffset CreatedAt, IReadOnlyList<GoodsReceiptLine> Lines);

public sealed record GoodsReceiptLine(Guid Id, int LineNumber, Guid PurchaseOrderLineId, Guid ItemId, Guid? LotId, IReadOnlyList<Guid> SerialIds, QuantityValue Quantity, QuantityValue RejectedQuantity, MoneyValue UnitCost, Guid? StorageLocationId, MoneyValue LandedCostAmount, string Ownership, Guid? OwnerPartyId);

public sealed record PurchaseReturn(Guid Id, int Version, string DocumentNumber, Guid LegalEntityId, Guid PurchaseOrderId, Guid PurchaseOrderLineId, string Status, QuantityValue Quantity, string ReasonCode, Guid StorageLocationId, IReadOnlyList<Guid> InventoryMovementRefs, string? AccountingReference, Guid CreatedBy, DateTimeOffset CreatedAt, string Ownership = "owned", Guid? OwnerPartyId = null);

public sealed record MatchResult(Guid Id, Guid SupplierInvoiceId, string SupplierInvoiceNumber, Guid LegalEntityId, Guid? PurchaseOrderId, Guid? GoodsReceiptId, string Currency, string Status, DateTimeOffset ComparedAt, IReadOnlyList<MatchResultLine> Lines);

public sealed record MatchResultLine(Guid Id, Guid? SupplierInvoiceLineId, Guid? PurchaseOrderLineId, Guid ItemId, string Uom, string Status, QuantityValue OrderedQuantity, QuantityValue ReceivedQuantity, QuantityValue InvoicedQuantity, MoneyValue InvoiceUnitPrice, MoneyValue OrderUnitPrice, QuantityValue QuantityVariance, MoneyValue PriceVariance, MoneyValue AmountVariance, bool WithinTolerance, string? OverrideReason, Guid? OverrideActorUserId, DateTimeOffset? OverriddenAt);

public sealed record ProcurementSettings(Guid LegalEntityId, decimal PriceTolerance, decimal QuantityTolerance, decimal OverReceiptTolerancePercent, int Version, DateTimeOffset? UpdatedAt, Guid? UpdatedByUserId);

public sealed record DeliveryPerformance(Guid SupplierId, Guid? LegalEntityId, DateOnly? FromDate, DateOnly? ToDate, DeliveryPerformanceTotals Totals, IReadOnlyList<DeliveryPerformanceLine> Lines);

public sealed record DeliveryPerformanceTotals(int OnTime, int Early, int Late, int TotalReceipts);

public sealed record DeliveryPerformanceLine(Guid PurchaseOrderId, Guid PurchaseOrderLineId, Guid ItemId, int OnTime, int Early, int Late);

public sealed record Rfq(
    Guid Id,
    int Version,
    string DocumentNumber,
    Guid LegalEntityId,
    string Status,
    DateTimeOffset ResponseDeadline,
    IReadOnlyList<Guid> InvitedSupplierIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<RfqLine> Lines,
    IReadOnlyList<RfqQuotation> Quotations);

public sealed record RfqLine(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityValue Quantity,
    Guid PurchaseRequisitionLineId);

public sealed record RfqQuotation(
    Guid Id,
    Guid SupplierQuotationId,
    Guid RfqId,
    Guid RfqLineId,
    Guid SupplierId,
    MoneyValue UnitPrice,
    string Uom,
    DateOnly DeliveryDate,
    string? PaymentTermsCode,
    string Status,
    DateTimeOffset ReceivedAt);

public sealed record RfqComparison(
    Guid RfqId,
    DateTimeOffset ComparedAt,
    IReadOnlyList<RfqComparisonLine> Lines);

public sealed record RfqComparisonLine(
    Guid RfqLineId,
    Guid ItemId,
    QuantityValue Quantity,
    IReadOnlyList<RfqRanking> Rankings);

public sealed record RfqRanking(
    Guid QuotationId,
    Guid SupplierId,
    MoneyValue UnitPrice,
    string Uom,
    DateOnly DeliveryDate,
    string? PaymentTermsCode,
    int? Rank,
    bool Eligible,
    string? ExclusionCode);
