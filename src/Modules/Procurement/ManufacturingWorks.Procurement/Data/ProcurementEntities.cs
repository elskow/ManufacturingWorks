using ManufacturingWorks.SharedKernel;
namespace ManufacturingWorks.Procurement;

public sealed record PurchaseRequisition
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid? DepartmentId { get; init; }
    public Guid RequesterId { get; init; }
    public string Status { get; init; } = "";
    public DateOnly RequiredDate { get; init; }
    public string Source { get; init; } = "";
    public string? PeggedDemandRef { get; init; }
    public decimal EstimatedTotal { get; init; }
    public string Currency { get; init; } = "";
    public Guid? ApprovalInstanceId { get; init; }
    public int ApprovalInstanceNumber { get; init; }
    public string? RejectionReason { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record PurchaseRequisitionLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PurchaseRequisitionId { get; init; }
    public int LineNumber { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal EstimatedUnitPrice { get; init; }
    public string Currency { get; init; } = "";
    public DateOnly NeedDate { get; init; }
    public string? PeggedDemandRef { get; init; }
}

public sealed record Rfq
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset ResponseDeadline { get; init; }
    public Guid[] InvitedSupplierIds { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record RfqLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RfqId { get; init; }
    public int LineNumber { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public Guid PurchaseRequisitionLineId { get; init; }
}

public sealed record SupplierQuotation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RfqId { get; init; }
    public Guid SupplierId { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset ReceivedAt { get; init; }
}

public sealed record SupplierQuotationLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SupplierQuotationId { get; init; }
    public Guid RfqLineId { get; init; }
    public decimal UnitPrice { get; init; }
    public string Currency { get; init; } = "";
    public string Uom { get; init; } = "";
    public DateOnly DeliveryDate { get; init; }
    public string? PaymentTermsCode { get; init; }
}

public sealed record PurchaseOrder
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public string Status { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid SupplierId { get; init; }
    public Guid? CounterpartLegalEntityId { get; init; }
    public Guid? IntercompanySalesOrderId { get; init; }
    public string Currency { get; init; } = "";
    public string SourceType { get; init; } = "";
    public Guid SourceDocumentId { get; init; }
    public string? SourceDocumentNumber { get; init; }
    public string? PaymentTermsCode { get; init; }
    public DateOnly PromisedDate { get; init; }
    public decimal OrderedTotal { get; init; }
    public Guid? ApprovalInstanceId { get; init; }
    public int ApprovalInstanceNumber { get; init; }
    public string? RejectionReason { get; init; }
    public string? CloseReason { get; init; }
    public DateTimeOffset? IssuedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public Guid CreatedBy { get; init; }
}

public sealed record PurchaseOrderLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PurchaseOrderId { get; init; }
    public int LineNumber { get; init; }
    public Guid ItemId { get; init; }
    public string Uom { get; init; } = "";
    public string TaxCode { get; init; } = "";
    public decimal OrderedQuantity { get; init; }
    public decimal ReceivedQuantity { get; init; }
    public decimal InvoicedQuantity { get; init; }
    public decimal? InvoicedUnitPrice { get; init; }
    public decimal CancelledQuantity { get; init; }
    public decimal WaivedQuantity { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
    public DateTimeOffset? WaivedAt { get; init; }
    public decimal UnitPrice { get; init; }
    public string PriceSource { get; init; } = "";
    public Guid? PriceReferenceId { get; init; }
    public DateOnly PromisedDate { get; init; }
}

public sealed record PurchaseOrderVersion
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PurchaseOrderId { get; init; }
    public int Version { get; init; }
    public string Status { get; init; } = "";
    public string? Reason { get; init; }
    public string LinesJson { get; init; } = "";
    public Guid ActorUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record GoodsReceipt
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Number { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid PurchaseOrderId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid? StorageLocationId { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    public Guid ActorUserId { get; init; }
    public Guid? StockPostingId { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset? PostedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record GoodsReceiptLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid GoodsReceiptId { get; init; }
    public int LineNumber { get; init; }
    public Guid PurchaseOrderLineId { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public decimal RejectedQuantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitCost { get; init; }
    public string Currency { get; init; } = "";
    public Guid? LotId { get; init; }
    public Guid[] SerialIds { get; init; } = [];
    public Guid? StorageLocationId { get; init; }
    public decimal LandedCostAmount { get; init; }
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
}

public sealed record PurchaseReturn
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid PurchaseOrderId { get; init; }
    public string Status { get; init; } = "";
    public Guid? StockPostingId { get; init; }
    public string? AccountingReference { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
}

public sealed record PurchaseOrderInvoiceLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SupplierInvoiceId { get; init; }
    public Guid PurchaseOrderId { get; init; }
    public Guid PurchaseOrderLineId { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public DateOnly EffectiveDate { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record PurchaseReturnLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PurchaseReturnId { get; init; }
    public int LineNumber { get; init; }
    public Guid PurchaseOrderLineId { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public string ReasonCode { get; init; } = "";
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid[] SerialIds { get; init; } = [];
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
}

public sealed record ApprovalAction
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string EntityType { get; init; } = "";
    public Guid EntityId { get; init; }
    public int EntityVersion { get; init; }
    public string Action { get; init; } = "";
    public Guid ActorUserId { get; init; }
    public string? Reason { get; init; }
    public Guid? ApprovalInstanceId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ProcurementSettings
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public decimal PriceTolerance { get; init; }
    public decimal QuantityTolerance { get; init; }
    public decimal OverReceiptTolerancePercent { get; init; }
    public int Version { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public Guid UpdatedByUserId { get; init; }
}

public sealed record SupplierInvoiceMatch
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SupplierInvoiceId { get; init; }
    public string SupplierInvoiceNumber { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid? PurchaseOrderId { get; init; }
    public Guid? GoodsReceiptId { get; init; }
    public string Currency { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTimeOffset ComparedAt { get; init; }
    public int Version { get; init; }
}

public sealed record SupplierInvoiceMatchLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SupplierInvoiceMatchId { get; init; }
    public int LineNumber { get; init; }
    public Guid? SupplierInvoiceLineId { get; init; }
    public Guid? PurchaseOrderLineId { get; init; }
    public Guid ItemId { get; init; }
    public string Uom { get; init; } = "";
    public string Status { get; init; } = "";
    public decimal OrderedQuantity { get; init; }
    public decimal ReceivedQuantity { get; init; }
    public decimal InvoicedQuantity { get; init; }
    public decimal InvoiceUnitPrice { get; init; }
    public decimal OrderUnitPrice { get; init; }
    public decimal QuantityVariance { get; init; }
    public decimal PriceVariance { get; init; }
    public decimal AmountVariance { get; init; }
    public bool WithinTolerance { get; init; }
    public string? OverrideReason { get; init; }
    public Guid? OverrideActorUserId { get; init; }
    public DateTimeOffset? OverriddenAt { get; init; }
}

public sealed record OutboxMessage : IOutboxMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public string CorrelationId { get; set; } = "";
}

public sealed record IdempotencyKey
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Operation { get; init; } = "";
    public string Key { get; init; } = "";
    public string RequestFingerprint { get; init; } = "";
    public Guid ResourceId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}
