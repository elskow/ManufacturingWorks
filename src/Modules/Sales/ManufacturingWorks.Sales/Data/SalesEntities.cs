using ManufacturingWorks.SharedKernel;
namespace ManufacturingWorks.Sales;

public sealed record Quotation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid CurrentRevisionId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid CustomerId { get; init; }
    public string Status { get; init; } = "";
    public DateOnly QuotationDate { get; init; }
    public DateOnly RequestedDeliveryDate { get; init; }
    public DateOnly ValidityEndDate { get; init; }
    public string Currency { get; init; } = "";
    public decimal TotalAmount { get; init; }
    public DateTimeOffset? AcceptedAt { get; init; }
    public string? RejectionReason { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record QuotationRevision
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid QuotationId { get; init; }
    public int RevisionNumber { get; init; }
    public int Version { get; init; }
    public string Status { get; init; } = "";
    public DateOnly QuotationDate { get; init; }
    public DateOnly RequestedDeliveryDate { get; init; }
    public DateOnly ValidityEndDate { get; init; }
    public string Currency { get; init; } = "";
    public decimal TotalAmount { get; init; }
    public DateTimeOffset? AcceptedAt { get; init; }
    public string? RejectionReason { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record QuotationRevisionLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RevisionId { get; init; }
    public int LineNumber { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public string PriceSource { get; init; } = "";
    public Guid? PriceReferenceId { get; init; }
    public string? PriceListCode { get; init; }
    public decimal? PriceBreakMinimumQuantity { get; init; }
    public decimal DiscountPercent { get; init; }
    public decimal AppliedMaxDiscountPercent { get; init; }
    public Guid? DiscountOverrideActorId { get; init; }
    public string? DiscountOverrideReason { get; init; }
    public string Currency { get; init; } = "";
    public decimal LineAmount { get; init; }
}

public sealed record SalesOrder
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid CustomerId { get; init; }
    public Guid? CounterpartLegalEntityId { get; init; }
    public Guid? IntercompanyPurchaseOrderId { get; init; }
    public Guid? SourceQuotationId { get; init; }
    public string? CustomerPurchaseOrderNumber { get; init; }
    public DateOnly? CustomerPurchaseOrderDate { get; init; }
    public string? ShipToName { get; init; }
    public string? ShipToLine1 { get; init; }
    public string? ShipToLine2 { get; init; }
    public string? ShipToCity { get; init; }
    public string? ShipToPostalCode { get; init; }
    public string? ShipToCountryCode { get; init; }
    public string? ShipToContactName { get; init; }
    public string? ShipToContactEmail { get; init; }
    public string? ShipToContactPhone { get; init; }
    public string Status { get; init; } = "";
    public DateOnly OrderDate { get; init; }
    public DateOnly RequestedDeliveryDate { get; init; }
    public string Currency { get; init; } = "";
    public decimal TotalAmount { get; init; }
    public decimal? CreditExposure { get; init; }
    public decimal? CreditLimit { get; init; }
    public string? CreditDecision { get; init; }
    public DateTimeOffset? CreditObservedAt { get; init; }
    public Guid? CreditOverrideActorId { get; init; }
    public string? CreditOverrideReason { get; init; }
    public string? CancellationReason { get; init; }
    public string? RejectionReason { get; init; }
    public DateTimeOffset? ConfirmedAt { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record SalesOrderLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SalesOrderId { get; init; }
    public int LineNumber { get; init; }
    public Guid? SourceQuotationLineId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid? StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string Uom { get; init; } = "";
    public DateOnly RequiredDate { get; init; }
    public decimal OrderedQuantity { get; init; }
    public decimal ReservedQuantity { get; init; }
    public decimal DeliveredQuantity { get; init; }
    public decimal InvoicedQuantity { get; init; }
    public decimal ReturnedQuantity { get; init; }
    public decimal CancelledQuantity { get; init; }
    public decimal BackorderQuantity { get; init; }
    public Guid? ReservationId { get; init; }
    public decimal UnitPrice { get; init; }
    public string PriceSource { get; init; } = "";
    public Guid? PriceReferenceId { get; init; }
    public string? PriceListCode { get; init; }
    public decimal? PriceBreakMinimumQuantity { get; init; }
    public decimal DiscountPercent { get; init; }
    public decimal AppliedMaxDiscountPercent { get; init; }
    public Guid? DiscountOverrideActorId { get; init; }
    public string? DiscountOverrideReason { get; init; }
    public string Currency { get; init; } = "";
    public decimal LineAmount { get; init; }
    public decimal InvoicedAmount { get; init; }
}

public sealed record SalesOrderLineReservation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SalesOrderLineId { get; init; }
    public Guid ReservationId { get; init; }
    public decimal Quantity { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record DeliveryRequest
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid SalesOrderId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid WarehouseId { get; init; }
    public string Status { get; init; } = "";
    public DateOnly ShipDate { get; init; }
    public DateTimeOffset? ConfirmedAt { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
    public string? CancellationReason { get; init; }
    public DateTimeOffset? GoodsIssueAt { get; init; }
    public DateOnly? GoodsIssueDate { get; init; }
    public Guid? StockPostingId { get; init; }
    public string? StockPostingNumber { get; init; }
    public Guid? InvoiceId { get; init; }
    public string? InvoiceNumber { get; init; }
    public DateOnly? InvoiceDate { get; init; }
    public string? ShipToName { get; init; }
    public string? ShipToLine1 { get; init; }
    public string? ShipToLine2 { get; init; }
    public string? ShipToCity { get; init; }
    public string? ShipToPostalCode { get; init; }
    public string? ShipToCountryCode { get; init; }
    public string? ShipToContactName { get; init; }
    public string? ShipToContactEmail { get; init; }
    public string? ShipToContactPhone { get; init; }
    public string? ShippingInstructions { get; init; }
    public string? Carrier { get; init; }
    public string? TrackingNumber { get; init; }
    public string? SpecialHandling { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record DeliveryRequestLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid DeliveryRequestId { get; init; }
    public int LineNumber { get; init; }
    public Guid SalesOrderLineId { get; init; }
    public Guid ItemId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public Guid StorageLocationId { get; init; }
    public decimal RequestedQuantity { get; init; }
    public decimal DeliveredQuantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public decimal DiscountPercent { get; init; }
    public string Currency { get; init; } = "";
    public decimal LineAmount { get; init; }
}

public sealed record PickTask
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Number { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid DeliveryRequestId { get; init; }
    public string Status { get; init; } = "";
    public Guid WarehouseId { get; init; }
    public Guid? StorageLocationId { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}

public sealed record PickTaskLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PickTaskId { get; init; }
    public int LineNumber { get; init; }
    public Guid DeliveryRequestLineId { get; init; }
    public Guid ItemId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal PickedQuantity { get; init; }
    public Guid? StorageLocationId { get; init; }
    public string Status { get; init; } = "";
}

public sealed record PackRecord
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid DeliveryRequestId { get; init; }
    public string PackageNumber { get; init; } = "";
    public string PackageType { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal? GrossWeight { get; init; }
    public string? Dimensions { get; init; }
    public Guid PackedBy { get; init; }
    public DateTimeOffset PackedAt { get; init; }
}

public sealed record PackRecordLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PackRecordId { get; init; }
    public Guid DeliveryRequestLineId { get; init; }
    public Guid ItemId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
}

public sealed record Shipment
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string ShipmentNumber { get; init; } = "";
    public Guid DeliveryRequestId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid WarehouseId { get; init; }
    public string Status { get; init; } = "";
    public string Carrier { get; init; } = "";
    public string? TrackingNumber { get; init; }
    public DateTimeOffset? ShippedAt { get; init; }
    public DateTimeOffset? EstimatedDeliveryAt { get; init; }
    public DateTimeOffset? DeliveredAt { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record ShipmentPackage
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ShipmentId { get; init; }
    public Guid PackRecordId { get; init; }
    public string PackageNumber { get; init; } = "";
    public string PackageType { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal? GrossWeight { get; init; }
    public string? Dimensions { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ShipmentEvent
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ShipmentId { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public string Status { get; init; } = "";
    public string? Location { get; init; }
    public string? Description { get; init; }
    public Guid RecordedBy { get; init; }
    public int ShipmentVersion { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ProofOfDelivery
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public Guid ShipmentId { get; init; }
    public string RecipientName { get; init; } = "";
    public DateTimeOffset ReceivedAt { get; init; }
    public string? SignatureText { get; init; }
    public string? Note { get; init; }
    public string? PhotoReference { get; init; }
    public string? DocumentReference { get; init; }
    public Guid RecordedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record CustomerInvoiceRequest
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SalesOrderId { get; init; }
    public Guid DeliveryRequestId { get; init; }
    public Guid CustomerId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Currency { get; init; } = "";
    public string? PaymentTermsCode { get; init; }
    public string? TaxRegistration { get; init; }
    public string IdempotencyKey { get; init; } = "";
    public DateOnly InvoiceDate { get; init; }
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal TotalAmount { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset RequestedAt { get; init; }
    public string? FailureCode { get; init; }
    public Guid? InvoiceId { get; init; }
    public string? InvoiceNumber { get; init; }
    public Guid CreatedBy { get; init; }
}

public sealed record CustomerInvoiceRequestLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid CustomerInvoiceRequestId { get; init; }
    public int LineNumber { get; init; }
    public Guid SalesOrderLineId { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public decimal LineAmount { get; init; }
    public string? TaxCode { get; init; }
    public string? Description { get; init; }
}

public sealed record SalesReturn
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid SalesOrderId { get; init; }
    public Guid DeliveryRequestId { get; init; }
    public Guid CustomerId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Status { get; init; } = "";
    public string Reason { get; init; } = "";
    public DateTimeOffset? AuthorizedAt { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
    public string? CancellationReason { get; init; }
    public Guid? StockPostingId { get; init; }
    public string? StockPostingNumber { get; init; }
    public string StockStatus { get; init; } = "";
    public string? DispositionReference { get; init; }
    public Guid? CreditNoteId { get; init; }
    public string? AccountingReference { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record SalesReturnLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SalesReturnId { get; init; }
    public int LineNumber { get; init; }
    public Guid SalesOrderLineId { get; init; }
    public Guid DeliveryRequestLineId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string Uom { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal DiscountPercent { get; init; }
    public string Currency { get; init; } = "";
    public decimal LineAmount { get; init; }
    public string StockStatus { get; init; } = "";
    public string? DispositionReference { get; init; }
}

public sealed record SalesOrderAmendment
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SalesOrderId { get; init; }
    public int OrderVersion { get; init; }
    public int PreviousOrderVersion { get; init; }
    public string Status { get; init; } = "";
    public string PreviousStatus { get; init; } = "";
    public string Reason { get; init; } = "";
    public decimal PreviousTotalAmount { get; init; }
    public decimal TotalAmount { get; init; }
    public string Currency { get; init; } = "";
    public string LinesJson { get; init; } = "";
    public Guid ActorUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record IdempotencyKey
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Operation { get; init; } = "";
    public string Key { get; init; } = "";
    public Guid ResourceId { get; init; }
    public string? RequestFingerprint { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record OutboxMessage : IOutboxMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public string CorrelationId { get; set; } = "";
    public DateTimeOffset? DispatchedAt { get; set; }
}

public sealed record SalesInboxMessage
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Module { get; init; } = "";
    public Guid EventId { get; init; }
    public string Type { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset ProcessedAt { get; init; }
    public string? FailureCode { get; init; }
}

public sealed record MarketplaceConnector
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Provider { get; init; } = "";
    public string ExternalShopId { get; init; } = "";
    public string Name { get; init; } = "";
    public Guid DefaultCustomerId { get; init; }
    public Guid DefaultWarehouseId { get; init; }
    public Guid? DefaultStorageLocationId { get; init; }
    public int DefaultRequestedDeliveryDays { get; init; }
    public bool Active { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}
