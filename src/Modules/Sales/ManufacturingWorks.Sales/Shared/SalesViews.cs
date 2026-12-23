namespace ManufacturingWorks.Sales;

internal sealed record CreditCheckView(
    MoneyView? Exposure,
    MoneyView? CreditLimit,
    string Decision,
    DateTimeOffset? ObservedAt);

internal sealed record CreateQuotationLinePayload(
    Guid ItemId,
    QuantityPayload? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? DiscountPercent,
    string? DiscountOverrideReason);

internal sealed record CreateQuotationRequest(
    Guid LegalEntityId,
    Guid CustomerId,
    DateOnly QuotationDate,
    DateOnly RequestedDeliveryDate,
    IReadOnlyList<CreateQuotationLinePayload>? Lines);

internal sealed record QuotationLineView(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityView Quantity,
    string Uom,
    MoneyView UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityView? PriceBreakMinimumQuantity,
    string DiscountPercent,
    string AppliedMaxDiscountPercent,
    Guid? DiscountOverrideActorId,
    string? DiscountOverrideReason,
    string Currency,
    MoneyView LineAmount);

internal sealed record QuotationView(
    Guid Id,
    string QuotationNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    string Status,
    DateOnly QuotationDate,
    DateOnly RequestedDeliveryDate,
    DateOnly ValidityEndDate,
    string Currency,
    MoneyView TotalAmount,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RejectedAt,
    string? RejectionReason,
    IReadOnlyList<QuotationLineView> Lines,
    int Version,
    Guid CurrentRevisionId,
    int RevisionNumber);

internal sealed record RejectQuotationRequest(string? Reason);

internal sealed record UpdateQuotationRevisionRequest(
    DateOnly QuotationDate,
    DateOnly RequestedDeliveryDate,
    IReadOnlyList<CreateQuotationLinePayload>? Lines);

internal sealed record QuotationRevisionView(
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
    MoneyView TotalAmount,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RejectedAt,
    string? RejectionReason,
    IReadOnlyList<QuotationLineView> Lines,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version);

internal sealed record CreateSalesOrderLinePayload(
    Guid ItemId,
    QuantityPayload? Quantity,
    string? Uom,
    Guid WarehouseId,
    Guid? StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    DateOnly? RequiredDate,
    MoneyPayload? UnitPrice,
    string? DiscountPercent,
    string? DiscountOverrideReason);

internal sealed record ShipToSnapshotPayload(
    string? Name = null,
    string? Line1 = null,
    string? Line2 = null,
    string? City = null,
    string? PostalCode = null,
    string? CountryCode = null,
    string? ContactName = null,
    string? ContactEmail = null,
    string? ContactPhone = null);

internal sealed record ShipToView(
    string Name,
    string Line1,
    string? Line2,
    string? City,
    string? PostalCode,
    string? CountryCode,
    string? ContactName,
    string? ContactEmail,
    string? ContactPhone);

internal sealed record CreateSalesOrderRequest(
    Guid LegalEntityId,
    Guid CustomerId,
    Guid? CounterpartLegalEntityId,
    Guid? IntercompanyPurchaseOrderId,
    Guid? SourceQuotationId,
    DateOnly OrderDate,
    DateOnly RequestedDeliveryDate,
    IReadOnlyList<CreateSalesOrderLinePayload>? Lines,
    string? CustomerPurchaseOrderNumber = null,
    DateOnly? CustomerPurchaseOrderDate = null,
    ShipToSnapshotPayload? ShipTo = null);

internal sealed record ConfirmSalesOrderRequest(string? OverrideReason);

internal sealed record LinkIntercompanyPurchaseOrderRequest(
    Guid? PurchaseOrderId,
    Guid? CounterpartLegalEntityId);

internal sealed record ReserveSalesOrderLinePayload(
    Guid SalesOrderLineId,
    Guid? StorageLocationId,
    Guid? LotId,
    Guid? SerialId);

internal sealed record ReserveSalesOrderRequest(IReadOnlyList<ReserveSalesOrderLinePayload>? Lines);

internal sealed record CancelSalesOrderRequest(string? Reason);

internal sealed record RejectSalesOrderRequest(string? Reason);

internal sealed record CancelSalesOrderLineRequest(string? Quantity, string? Reason);

internal sealed record AmendSalesOrderLinePayload(
    Guid? SalesOrderLineId,
    Guid? ItemId,
    QuantityPayload? Quantity,
    string? Uom,
    Guid? WarehouseId,
    Guid? StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    DateOnly? RequiredDate,
    MoneyPayload? UnitPrice,
    string? DiscountPercent,
    string? DiscountOverrideReason);

internal sealed record AmendSalesOrderRequest(
    string? Reason,
    IReadOnlyList<AmendSalesOrderLinePayload>? Lines,
    string? CreditOverrideReason = null);

internal sealed record SalesOrderAmendmentLineView(
    Guid SalesOrderLineId,
    int LineNumber,
    Guid ItemId,
    string Uom,
    DateOnly RequiredDate,
    QuantityView OrderedQuantity,
    QuantityView ReservedQuantity,
    QuantityView DeliveredQuantity,
    MoneyView UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityView? PriceBreakMinimumQuantity,
    string DiscountPercent,
    string AppliedMaxDiscountPercent,
    Guid? DiscountOverrideActorId,
    string? DiscountOverrideReason,
    MoneyView LineAmount,
    string Currency);

internal sealed record SalesOrderAmendmentView(
    Guid Id,
    Guid SalesOrderId,
    int OrderVersion,
    int PreviousOrderVersion,
    string Status,
    string PreviousStatus,
    string Reason,
    MoneyView PreviousTotalAmount,
    MoneyView TotalAmount,
    string Currency,
    Guid ActorUserId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<SalesOrderAmendmentLineView> Lines);

internal sealed record SalesOrderLineView(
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
    QuantityView OrderedQuantity,
    QuantityView ReservedQuantity,
    QuantityView DeliveredQuantity,
    QuantityView InvoicedQuantity,
    QuantityView ReturnedQuantity,
    QuantityView CancelledQuantity,
    QuantityView BackorderQuantity,
    MoneyView InvoicedAmount,
    MoneyView UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityView? PriceBreakMinimumQuantity,
    string DiscountPercent,
    string AppliedMaxDiscountPercent,
    Guid? DiscountOverrideActorId,
    string? DiscountOverrideReason,
    string Currency,
    MoneyView LineAmount);

internal sealed record SalesOrderView(
    Guid Id,
    string OrderNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid? SourceQuotationId,
    string Status,
    DateOnly OrderDate,
    DateOnly RequestedDeliveryDate,
    string Currency,
    MoneyView TotalAmount,
    CreditCheckView? CreditCheck,
    Guid? CreditOverrideActorId,
    string? CreditOverrideReason,
    string? CancellationReason,
    string? RejectionReason,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? RejectedAt,
    Guid CreatedBy,
    IReadOnlyList<SalesOrderLineView> Lines,
    int Version,
    Guid? CounterpartLegalEntityId,
    Guid? IntercompanyPurchaseOrderId,
    string? CustomerPurchaseOrderNumber,
    DateOnly? CustomerPurchaseOrderDate,
    ShipToView? ShipTo);

internal sealed record CreateDeliveryRequestLinePayload(
    Guid SalesOrderLineId,
    QuantityPayload? Quantity,
    Guid? LotId,
    Guid? SerialId,
    Guid? StorageLocationId);

internal sealed record CreateDeliveryRequestRequest(
    Guid SalesOrderId,
    Guid WarehouseId,
    DateOnly ShipDate,
    IReadOnlyList<CreateDeliveryRequestLinePayload>? Lines,
    ShipToSnapshotPayload? ShipTo = null);

internal sealed record ShipmentSummaryView(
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

internal sealed record DeliveryRequestLineView(
    Guid Id,
    int LineNumber,
    Guid SalesOrderLineId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    Guid StorageLocationId,
    QuantityView RequestedQuantity,
    QuantityView DeliveredQuantity,
    MoneyView UnitPrice,
    MoneyView LineAmount,
    QuantityView PickedQuantity,
    QuantityView PackedQuantity);

internal sealed record DeliveryRequestView(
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
    ShipToView? ShipTo,
    IReadOnlyList<DeliveryRequestLineView> Lines,
    int Version,
    string? ShippingInstructions,
    string? Carrier,
    string? TrackingNumber,
    string? SpecialHandling,
    Guid? PickTaskId,
    string? PickTaskNumber,
    string? PickTaskStatus,
    bool PackingComplete,
    ShipmentSummaryView? Shipment);

internal sealed record ShipmentPackageView(
    Guid Id,
    Guid PackRecordId,
    string PackageNumber,
    string PackageType,
    QuantityView Quantity,
    decimal? GrossWeight,
    string? Dimensions);

internal sealed record ShipmentEventView(
    Guid Id,
    DateTimeOffset OccurredAt,
    string Status,
    string? Location,
    string? Description,
    Guid RecordedBy,
    int ShipmentVersion,
    DateTimeOffset CreatedAt);

internal sealed record ProofOfDeliveryView(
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

internal sealed record ShipmentView(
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
    IReadOnlyList<ShipmentPackageView> Packages,
    IReadOnlyList<ShipmentEventView> Events,
    ProofOfDeliveryView? ProofOfDelivery);

internal sealed record CreateShipmentRequest(
    string? Carrier,
    string? TrackingNumber,
    DateTimeOffset? EstimatedDeliveryAt);

internal sealed record UpdateShipmentRequest(
    string? Carrier,
    string? TrackingNumber,
    DateTimeOffset? EstimatedDeliveryAt);

internal sealed record RecordShipmentEventRequest(
    DateTimeOffset? OccurredAt,
    string? Status,
    string? Location,
    string? Description);

internal sealed record RecordProofOfDeliveryRequest(
    string? RecipientName,
    DateTimeOffset? ReceivedAt,
    string? SignatureText,
    string? Note,
    string? PhotoReference,
    string? DocumentReference);

internal sealed record CancelShipmentRequest(string? Reason);

internal sealed record CancelDeliveryRequest(string? Reason);

internal sealed record UpdateDeliveryInstructionsRequest(
    string? ShippingInstructions,
    string? Carrier,
    string? TrackingNumber,
    string? SpecialHandling);

internal sealed record RecordPickLinePayload(
    Guid LineId,
    QuantityPayload? Quantity,
    Guid? LotId,
    Guid? SerialId,
    Guid? StorageLocationId);

internal sealed record RecordPicksRequest(IReadOnlyList<RecordPickLinePayload>? Lines);

internal sealed record CancelPickTaskRequest(string? Reason);

internal sealed record PickTaskLineView(
    Guid Id,
    int LineNumber,
    Guid DeliveryRequestLineId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity,
    QuantityView PickedQuantity,
    Guid? StorageLocationId,
    string Status);

internal sealed record PickTaskView(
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
    IReadOnlyList<PickTaskLineView> Lines,
    int Version);

internal sealed record PackContentPayload(
    Guid DeliveryRequestLineId,
    QuantityPayload? Quantity,
    Guid? LotId,
    Guid? SerialId);

internal sealed record PackPackagePayload(
    Guid? Id,
    int? Version,
    string? PackageType,
    string? Quantity,
    string? GrossWeight,
    string? Dimensions,
    IReadOnlyList<PackContentPayload>? Contents);

internal sealed record RecordPackingRequest(IReadOnlyList<PackPackagePayload>? Packages);

internal sealed record PackRecordLineView(
    Guid Id,
    Guid DeliveryRequestLineId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity);

internal sealed record PackRecordView(
    Guid Id,
    string PackageNumber,
    string PackageType,
    QuantityView Quantity,
    decimal? GrossWeight,
    string? Dimensions,
    Guid PackedBy,
    DateTimeOffset PackedAt,
    IReadOnlyList<PackRecordLineView> Contents,
    int Version);

internal sealed record DeliveryPackingLineView(
    Guid DeliveryRequestLineId,
    int LineNumber,
    Guid ItemId,
    QuantityView RequestedQuantity,
    QuantityView PackedQuantity,
    QuantityView RemainingQuantity);

internal sealed record DeliveryPackingView(
    Guid DeliveryRequestId,
    IReadOnlyList<PackRecordView> Packages,
    IReadOnlyList<DeliveryPackingLineView> Lines,
    bool PackingComplete,
    int Version);

internal sealed record CreateCustomerInvoiceRequestRequest(
    Guid SalesOrderId,
    Guid DeliveryRequestId);

internal sealed record CustomerInvoiceRequestLineView(
    Guid Id,
    int LineNumber,
    Guid SalesOrderLineId,
    Guid ItemId,
    QuantityView Quantity,
    MoneyView UnitPrice,
    MoneyView LineAmount,
    string? TaxCode);

internal sealed record CustomerInvoiceRequestView(
    Guid Id,
    Guid SalesOrderId,
    Guid DeliveryRequestId,
    Guid CustomerId,
    Guid LegalEntityId,
    string Currency,
    string? PaymentTermsCode,
    string? TaxRegistration,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView TotalAmount,
    string Status,
    DateOnly InvoiceDate,
    DateTimeOffset RequestedAt,
    string? FailureCode,
    Guid? InvoiceId,
    string? InvoiceNumber,
    IReadOnlyList<CustomerInvoiceRequestLineView> Lines);

internal sealed record CreateSalesReturnLinePayload(
    Guid SalesOrderLineId,
    Guid ItemId,
    QuantityPayload? Quantity,
    string? Uom,
    Guid? LotId,
    Guid? SerialId,
    Guid? DeliveryRequestLineId,
    Guid? StorageLocationId);

internal sealed record CreateSalesReturnRequest(
    Guid SalesOrderId,
    Guid DeliveryRequestId,
    string? Reason,
    IReadOnlyList<CreateSalesReturnLinePayload>? Lines);

internal sealed record CancelSalesReturnRequest(string? Reason);

internal sealed record SalesReturnLineView(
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
    QuantityView Quantity,
    MoneyView UnitPrice,
    MoneyView LineAmount,
    string? StockStatus,
    string? DispositionReference,
    string? LotStatus,
    bool AwaitingQualityDisposition);

internal sealed record SalesReturnView(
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
    IReadOnlyList<SalesReturnLineView> Lines,
    int Version);
