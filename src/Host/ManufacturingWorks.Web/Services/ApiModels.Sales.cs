using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record CreditCheckResult(MoneyValue? Exposure, MoneyValue? CreditLimit, string Decision, DateTimeOffset? ObservedAt);

public sealed record ShipToSnapshot(
    string Name,
    string Line1,
    string? Line2,
    string? City,
    string? PostalCode,
    string? CountryCode,
    string? ContactName,
    string? ContactEmail,
    string? ContactPhone);

public sealed record QuotationLine(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityValue Quantity,
    string Uom,
    MoneyValue UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityValue? PriceBreakMinimumQuantity,
    string DiscountPercent,
    string AppliedMaxDiscountPercent,
    Guid? DiscountOverrideActorId,
    string? DiscountOverrideReason,
    string Currency,
    MoneyValue LineAmount);

public sealed record Quotation(
    Guid Id,
    string QuotationNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    string Status,
    DateOnly QuotationDate,
    DateOnly RequestedDeliveryDate,
    DateOnly ValidityEndDate,
    string Currency,
    MoneyValue TotalAmount,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RejectedAt,
    string? RejectionReason,
    IReadOnlyList<QuotationLine> Lines,
    int Version,
    Guid CurrentRevisionId,
    int RevisionNumber);

public sealed record QuotationRevision(
    Guid Id,
    Guid QuotationId,
    string QuotationNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    int RevisionNumber,
    string Status,
    bool IsCurrent,
    DateOnly QuotationDate,
    DateOnly RequestedDeliveryDate,
    DateOnly ValidityEndDate,
    string Currency,
    MoneyValue TotalAmount,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RejectedAt,
    string? RejectionReason,
    IReadOnlyList<QuotationLine> Lines,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version);

public sealed record SalesOrderLine(
    Guid Id,
    int LineNumber,
    Guid? SourceQuotationLineId,
    Guid ItemId,
    Guid WarehouseId,
    Guid? StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string Uom,
    DateOnly RequiredDate,
    QuantityValue OrderedQuantity,
    QuantityValue ReservedQuantity,
    QuantityValue DeliveredQuantity,
    QuantityValue InvoicedQuantity,
    QuantityValue ReturnedQuantity,
    QuantityValue CancelledQuantity,
    QuantityValue BackorderQuantity,
    MoneyValue InvoicedAmount,
    MoneyValue UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityValue? PriceBreakMinimumQuantity,
    string DiscountPercent,
    string AppliedMaxDiscountPercent,
    Guid? DiscountOverrideActorId,
    string? DiscountOverrideReason,
    string Currency,
    MoneyValue LineAmount);

public sealed record SalesOrder(
    Guid Id,
    string OrderNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid? SourceQuotationId,
    string Status,
    DateOnly OrderDate,
    DateOnly RequestedDeliveryDate,
    string Currency,
    MoneyValue TotalAmount,
    CreditCheckResult? CreditCheck,
    Guid? CreditOverrideActorId,
    string? CreditOverrideReason,
    string? CancellationReason,
    string? RejectionReason,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? RejectedAt,
    Guid CreatedBy,
    IReadOnlyList<SalesOrderLine> Lines,
    int Version,
    Guid? CounterpartLegalEntityId,
    Guid? IntercompanyPurchaseOrderId,
    string? CustomerPurchaseOrderNumber,
    DateOnly? CustomerPurchaseOrderDate,
    ShipToSnapshot? ShipTo);

public sealed record SalesOrderAmendmentLine(
    Guid SalesOrderLineId,
    int LineNumber,
    Guid ItemId,
    string Uom,
    DateOnly RequiredDate,
    QuantityValue OrderedQuantity,
    QuantityValue ReservedQuantity,
    QuantityValue DeliveredQuantity,
    MoneyValue UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityValue? PriceBreakMinimumQuantity,
    string DiscountPercent,
    string AppliedMaxDiscountPercent,
    Guid? DiscountOverrideActorId,
    string? DiscountOverrideReason,
    MoneyValue LineAmount,
    string Currency);

public sealed record SalesOrderAmendment(
    Guid Id,
    Guid SalesOrderId,
    int OrderVersion,
    int PreviousOrderVersion,
    string Status,
    string PreviousStatus,
    string Reason,
    MoneyValue PreviousTotalAmount,
    MoneyValue TotalAmount,
    string Currency,
    Guid ActorUserId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<SalesOrderAmendmentLine> Lines);

public sealed record DeliveryRequestLine(
    Guid Id,
    int LineNumber,
    Guid SalesOrderLineId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    Guid StorageLocationId,
    QuantityValue RequestedQuantity,
    QuantityValue DeliveredQuantity,
    MoneyValue UnitPrice,
    MoneyValue LineAmount,
    QuantityValue PickedQuantity,
    QuantityValue PackedQuantity);

public sealed record DeliveryRequest(
    Guid Id,
    string DeliveryRequestNumber,
    Guid SalesOrderId,
    Guid LegalEntityId,
    Guid WarehouseId,
    string Status,
    DateOnly ShipDate,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? CancelledAt,
    string? CancellationReason,
    Guid? StockPostingId,
    string? StockPostingNumber,
    Guid? InvoiceId,
    string? InvoiceNumber,
    DateOnly? InvoiceDate,
    DateTimeOffset? GoodsIssueAt,
    DateOnly? GoodsIssueDate,
    ShipToSnapshot? ShipTo,
    IReadOnlyList<DeliveryRequestLine> Lines,
    int Version,
    string? ShippingInstructions,
    string? Carrier,
    string? TrackingNumber,
    string? SpecialHandling,
    Guid? PickTaskId,
    string? PickTaskNumber,
    string? PickTaskStatus,
    bool PackingComplete,
    ShipmentSummary? Shipment);

public sealed record ShipmentSummary(
    Guid Id,
    string ShipmentNumber,
    string Status,
    string Carrier,
    string? TrackingNumber,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? EstimatedDeliveryAt,
    DateTimeOffset? DeliveredAt,
    string? RecipientName,
    DateTimeOffset? ReceivedAt,
    int Version);

public sealed record ShipmentPackage(
    Guid Id,
    Guid PackRecordId,
    string PackageNumber,
    string PackageType,
    QuantityValue Quantity,
    decimal? GrossWeight,
    string? Dimensions);

public sealed record ShipmentEvent(
    Guid Id,
    DateTimeOffset OccurredAt,
    string Status,
    string? Location,
    string? Description,
    Guid RecordedBy,
    int ShipmentVersion,
    DateTimeOffset CreatedAt);

public sealed record ProofOfDelivery(
    Guid Id,
    Guid ShipmentId,
    string RecipientName,
    DateTimeOffset ReceivedAt,
    string? SignatureText,
    string? Note,
    string? PhotoReference,
    string? DocumentReference,
    Guid RecordedBy,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record Shipment(
    Guid Id,
    string ShipmentNumber,
    Guid DeliveryRequestId,
    string DeliveryRequestNumber,
    Guid SalesOrderId,
    string OrderNumber,
    Guid LegalEntityId,
    Guid WarehouseId,
    string Status,
    string Carrier,
    string? TrackingNumber,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? EstimatedDeliveryAt,
    DateTimeOffset? DeliveredAt,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version,
    IReadOnlyList<ShipmentPackage> Packages,
    IReadOnlyList<ShipmentEvent> Events,
    ProofOfDelivery? ProofOfDelivery);

public sealed record SalesPickTaskLine(
    Guid Id,
    int LineNumber,
    Guid DeliveryRequestLineId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity,
    QuantityValue PickedQuantity,
    Guid? StorageLocationId,
    string Status);

public sealed record SalesPickTask(
    Guid Id,
    string Number,
    Guid DeliveryRequestId,
    string DeliveryRequestNumber,
    Guid SalesOrderId,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid? StorageLocationId,
    string Status,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<SalesPickTaskLine> Lines,
    int Version);

public sealed record PackRecordLine(
    Guid Id,
    Guid DeliveryRequestLineId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity);

public sealed record PackRecord(
    Guid Id,
    string PackageNumber,
    string PackageType,
    QuantityValue Quantity,
    decimal? GrossWeight,
    string? Dimensions,
    Guid PackedBy,
    DateTimeOffset PackedAt,
    IReadOnlyList<PackRecordLine> Contents,
    int Version);

public sealed record DeliveryPackingLine(
    Guid DeliveryRequestLineId,
    int LineNumber,
    Guid ItemId,
    QuantityValue RequestedQuantity,
    QuantityValue PackedQuantity,
    QuantityValue RemainingQuantity);

public sealed record DeliveryPacking(
    Guid DeliveryRequestId,
    IReadOnlyList<PackRecord> Packages,
    IReadOnlyList<DeliveryPackingLine> Lines,
    bool PackingComplete,
    int Version);

public sealed record CustomerInvoiceRequestLine(
    Guid Id,
    int LineNumber,
    Guid SalesOrderLineId,
    Guid ItemId,
    QuantityValue Quantity,
    MoneyValue UnitPrice,
    MoneyValue LineAmount,
    string? TaxCode);

public sealed record CustomerInvoiceRequest(
    Guid Id,
    Guid SalesOrderId,
    Guid DeliveryRequestId,
    Guid CustomerId,
    Guid LegalEntityId,
    string Currency,
    string? PaymentTermsCode,
    string? TaxRegistration,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue TotalAmount,
    string Status,
    DateOnly InvoiceDate,
    DateTimeOffset RequestedAt,
    string? FailureCode,
    Guid? InvoiceId,
    string? InvoiceNumber,
    IReadOnlyList<CustomerInvoiceRequestLine> Lines);

public sealed record SalesReturnLine(
    Guid Id,
    int LineNumber,
    Guid SalesOrderLineId,
    Guid DeliveryRequestLineId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string Uom,
    QuantityValue Quantity,
    MoneyValue UnitPrice,
    MoneyValue LineAmount,
    string? StockStatus,
    string? DispositionReference,
    string? LotStatus,
    bool AwaitingQualityDisposition);

public sealed record SalesReturn(
    Guid Id,
    string ReturnNumber,
    Guid SalesOrderId,
    Guid DeliveryRequestId,
    Guid CustomerId,
    Guid LegalEntityId,
    string Status,
    string Reason,
    DateTimeOffset? AuthorizedAt,
    DateTimeOffset? CancelledAt,
    string? CancellationReason,
    Guid? StockPostingId,
    string? StockPostingNumber,
    string? StockStatus,
    string? DispositionReference,
    bool AwaitingQualityDisposition,
    Guid? CreditNoteId,
    string? AccountingReference,
    IReadOnlyList<SalesReturnLine> Lines,
    int Version);


public sealed record SalesPricePreview(
    MoneyValue UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityValue? PriceBreakMinimumQuantity,
    string Currency);

public sealed record SalesPricePreviewRequest(
    Guid LegalEntityId,
    Guid CustomerId,
    Guid ItemId,
    QuantityValue Quantity,
    string Uom,
    DateOnly PricingDate);
