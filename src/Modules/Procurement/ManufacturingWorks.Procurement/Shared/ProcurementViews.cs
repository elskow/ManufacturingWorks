namespace ManufacturingWorks.Procurement;

internal sealed record PurchaseOrderSourceView(
    string Type,
    Guid DocumentId,
    string? DocumentNumber);

internal sealed record CreatePurchaseRequisitionRequest(
    Guid LegalEntityId,
    Guid? DepartmentId,
    DateOnly RequiredDate,
    string? PeggedDemandRef,
    IReadOnlyList<PurchaseRequisitionLinePayload>? Lines);

internal sealed record CreateReplenishmentRequisitionRequest(
    Guid LegalEntityId,
    DateOnly? RequiredDate,
    IReadOnlyList<Guid>? ItemIds,
    string? Notes);

internal sealed record PurchaseRequisitionLinePayload(
    Guid ItemId,
    QuantityPayload? Quantity,
    MoneyPayload? EstimatedUnitPrice,
    DateOnly? NeedDate,
    string? PeggedDemandRef,
    MoneyPayload? UnitPrice = null);

internal sealed record PurchaseRequisitionDecisionRequest(string? Decision, string? Reason);

internal sealed record PurchaseRequisitionView(
    Guid Id,
    int Version,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid? DepartmentId,
    Guid RequesterId,
    string Status,
    DateOnly RequiredDate,
    string Source,
    string? PeggedDemandRef,
    MoneyView EstimatedTotal,
    Guid? ApprovalInstanceId,
    int ApprovalInstanceNumber,
    string? RejectionReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<PurchaseRequisitionLineView> Lines);

internal sealed record PurchaseRequisitionLineView(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityView Quantity,
    MoneyView EstimatedUnitPrice,
    DateOnly NeedDate,
    string? PeggedDemandRef);

internal sealed record CreateRfqRequest(
    Guid LegalEntityId,
    DateTimeOffset ResponseDeadline,
    IReadOnlyList<Guid>? InvitedSupplierIds,
    IReadOnlyList<CreateRfqLinePayload>? Lines);

internal sealed record CreateRfqLinePayload(
    Guid PurchaseRequisitionLineId,
    Guid ItemId,
    QuantityPayload? Quantity);

internal sealed record RecordSupplierQuotationRequest(
    Guid SupplierId,
    Guid RfqLineId,
    MoneyPayload? UnitPrice,
    string? Uom,
    DateOnly DeliveryDate,
    string? PaymentTermsCode);

internal sealed record RfqView(
    Guid Id,
    int Version,
    string DocumentNumber,
    Guid LegalEntityId,
    string Status,
    DateTimeOffset ResponseDeadline,
    IReadOnlyList<Guid> InvitedSupplierIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<RfqLineView> Lines,
    IReadOnlyList<SupplierQuotationView> Quotations);

internal sealed record RfqLineView(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityView Quantity,
    Guid PurchaseRequisitionLineId);

internal sealed record SupplierQuotationView(
    Guid Id,
    Guid SupplierQuotationId,
    Guid RfqId,
    Guid RfqLineId,
    Guid SupplierId,
    MoneyView UnitPrice,
    string Uom,
    DateOnly DeliveryDate,
    string? PaymentTermsCode,
    string Status,
    DateTimeOffset ReceivedAt);

internal sealed record QuotationComparisonView(
    Guid RfqId,
    DateTimeOffset ComparedAt,
    IReadOnlyList<QuotationComparisonLineView> Lines);

internal sealed record QuotationComparisonLineView(
    Guid RfqLineId,
    Guid ItemId,
    QuantityView Quantity,
    IReadOnlyList<QuotationRankingView> Rankings);

internal sealed record QuotationRankingView(
    Guid QuotationId,
    Guid SupplierId,
    MoneyView UnitPrice,
    string Uom,
    DateOnly DeliveryDate,
    string? PaymentTermsCode,
    int? Rank,
    bool Eligible,
    string? ExclusionCode);

internal sealed record CreatePurchaseOrderRequest(
    Guid LegalEntityId,
    Guid SupplierId,
    Guid? CounterpartLegalEntityId,
    Guid? IntercompanySalesOrderId,
    string? Currency,
    PurchaseOrderSourcePayload? Source,
    string? PaymentTermsCode,
    DateOnly PromisedDate,
    IReadOnlyList<CreatePurchaseOrderLinePayload>? Lines);

internal sealed record PurchaseOrderSourcePayload(string? Type, Guid DocumentId, string? DocumentNumber);

internal sealed record CreatePurchaseOrderLinePayload(
    Guid ItemId,
    QuantityPayload? Quantity,
    string? TaxCode,
    DateOnly? PromisedDate,
    MoneyPayload? UnitPrice);

internal sealed record AmendPurchaseOrderRequest(string? Reason, IReadOnlyList<AmendPurchaseOrderLinePayload>? Lines);

internal sealed record AmendPurchaseOrderLinePayload(
    Guid PurchaseOrderLineId,
    QuantityPayload? OrderedQuantity,
    MoneyPayload? UnitPrice,
    DateOnly? PromisedDate);

internal sealed record WaivePurchaseOrderRequest(string? Reason, IReadOnlyList<WaivePurchaseOrderLinePayload>? Lines);

internal sealed record WaivePurchaseOrderLinePayload(Guid PurchaseOrderLineId, QuantityPayload? WaivedQuantity);

internal sealed record RejectPurchaseOrderRequest(string? Reason);

internal sealed record ClosePurchaseOrderRequest(string? Reason);

internal sealed record CreateGoodsReceiptRequest(
    Guid LegalEntityId,
    Guid PurchaseOrderId,
    Guid WarehouseId,
    Guid? StorageLocationId,
    DateTimeOffset? ReceivedAt,
    IReadOnlyList<CreateGoodsReceiptLinePayload>? Lines,
    Guid? SupplierId = null);

internal sealed record CreateGoodsReceiptLinePayload(
    Guid PurchaseOrderLineId,
    QuantityPayload? Quantity,
    MoneyPayload? UnitCost,
    Guid? LotId,
    IReadOnlyList<Guid>? SerialIds,
    Guid? StorageLocationId,
    string? LotCode = null,
    DateTimeOffset? LotExpiresAt = null,
    string? SerialCode = null,
    QuantityPayload? RejectedQuantity = null,
    MoneyPayload? LandedCostAmount = null,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

internal sealed record CreatePurchaseReturnRequest(
    Guid PurchaseOrderId,
    Guid PurchaseOrderLineId,
    QuantityPayload? Quantity,
    string? ReasonCode,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId = null,
    IReadOnlyList<Guid>? SerialIds = null);

internal sealed record PurchaseOrderView(
    Guid Id,
    int Version,
    string DocumentNumber,
    string Status,
    Guid LegalEntityId,
    Guid SupplierId,
    string Currency,
    PurchaseOrderSourceView Source,
    string? PaymentTermsCode,
    DateOnly PromisedDate,
    MoneyView OrderedTotal,
    Guid? ApprovalInstanceId,
    int ApprovalInstanceNumber,
    string? RejectionReason,
    DateTimeOffset? IssuedAt,
    DateTimeOffset? ClosedAt,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<PurchaseOrderLineView> Lines,
    Guid? CounterpartLegalEntityId,
    Guid? IntercompanySalesOrderId,
    string? CloseReason = null);

internal sealed record LinkIntercompanySalesOrderRequest(
    Guid? SalesOrderId,
    Guid? CounterpartLegalEntityId);

internal sealed record PurchaseOrderLineView(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    string Uom,
    string TaxCode,
    QuantityView OrderedQuantity,
    QuantityView ReceivedQuantity,
    QuantityView InvoicedQuantity,
    QuantityView CancelledQuantity,
    QuantityView WaivedQuantity,
    QuantityView RemainingQuantity,
    MoneyView UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    DateOnly PromisedDate);

internal sealed record PurchaseOrderVersionView(
    int Version,
    string Status,
    string? Reason,
    Guid ActorUserId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<PurchaseOrderLineView> Lines);

internal sealed record PurchaseOrderVersionHistoryView(
    Guid PurchaseOrderId,
    string DocumentNumber,
    IReadOnlyList<PurchaseOrderVersionView> Versions);

internal sealed record GoodsReceiptView(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid PurchaseOrderId,
    Guid WarehouseId,
    Guid? StorageLocationId,
    DateTimeOffset ReceivedAt,
    Guid ActorUserId,
    Guid? StockPostingId,
    string Status,
    DateTimeOffset? PostedAt,
    DateTimeOffset CreatedAt,
    IReadOnlyList<GoodsReceiptLineView> Lines);

internal sealed record GoodsReceiptLineView(
    Guid Id,
    int LineNumber,
    Guid PurchaseOrderLineId,
    Guid ItemId,
    Guid? LotId,
    IReadOnlyList<Guid> SerialIds,
    QuantityView Quantity,
    QuantityView RejectedQuantity,
    MoneyView UnitCost,
    Guid? StorageLocationId,
    MoneyView LandedCostAmount,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record PurchaseReturnView(
    Guid Id,
    int Version,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid PurchaseOrderId,
    Guid PurchaseOrderLineId,
    string Status,
    QuantityView Quantity,
    string ReasonCode,
    Guid StorageLocationId,
    IReadOnlyList<Guid> InventoryMovementRefs,
    string? AccountingReference,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    string Ownership = "owned",
    Guid? OwnerPartyId = null);

internal sealed record DeliveryPerformanceView(
    Guid SupplierId,
    Guid? LegalEntityId,
    DateOnly? FromDate,
    DateOnly? ToDate,
    DeliveryPerformanceTotalsView Totals,
    IReadOnlyList<DeliveryPerformanceLineView> Lines);

internal sealed record DeliveryPerformanceTotalsView(int OnTime, int Early, int Late, int TotalReceipts);

internal sealed record DeliveryPerformanceLineView(
    Guid PurchaseOrderId,
    Guid PurchaseOrderLineId,
    Guid ItemId,
    int OnTime,
    int Early,
    int Late);

internal sealed record MatchResultView(
    Guid Id,
    Guid SupplierInvoiceId,
    string SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    string Currency,
    string Status,
    DateTimeOffset ComparedAt,
    IReadOnlyList<MatchResultLineView> Lines);

internal sealed record UpdateProcurementSettingsRequest(
    Guid LegalEntityId,
    decimal? PriceTolerance,
    decimal? QuantityTolerance,
    decimal? OverReceiptTolerancePercent = null);

internal sealed record ProcurementSettingsView(
    Guid LegalEntityId,
    decimal PriceTolerance,
    decimal QuantityTolerance,
    decimal OverReceiptTolerancePercent,
    int Version,
    DateTimeOffset? UpdatedAt,
    Guid? UpdatedByUserId);

internal sealed record MatchResultLineView(
    Guid Id,
    Guid? SupplierInvoiceLineId,
    Guid? PurchaseOrderLineId,
    Guid ItemId,
    string Uom,
    string Status,
    QuantityView OrderedQuantity,
    QuantityView ReceivedQuantity,
    QuantityView InvoicedQuantity,
    MoneyView InvoiceUnitPrice,
    MoneyView OrderUnitPrice,
    QuantityView QuantityVariance,
    MoneyView PriceVariance,
    MoneyView AmountVariance,
    bool WithinTolerance,
    string? OverrideReason,
    Guid? OverrideActorUserId,
    DateTimeOffset? OverriddenAt);

internal sealed record ClearMatchExceptionsRequest(
    IReadOnlyList<ClearMatchExceptionLinePayload>? Lines);

internal sealed record ClearMatchExceptionLinePayload(
    Guid LineId,
    string? Reason);
