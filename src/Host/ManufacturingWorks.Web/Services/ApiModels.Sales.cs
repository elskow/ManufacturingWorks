using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record CreditCheckResult(MoneyValue? Exposure, MoneyValue? CreditLimit, string Decision, DateTimeOffset? ObservedAt);

public sealed record QuotationLine(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityValue Quantity,
    string Uom,
    MoneyValue UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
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
    IReadOnlyList<QuotationLine> Lines,
    int Version);

public sealed record SalesOrderLine(
    Guid Id,
    int LineNumber,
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
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? CancelledAt,
    IReadOnlyList<SalesOrderLine> Lines,
    int Version,
    Guid? CounterpartLegalEntityId,
    Guid? IntercompanyPurchaseOrderId);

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
    MoneyValue LineAmount);

public sealed record DeliveryRequest(
    Guid Id,
    string DeliveryRequestNumber,
    Guid SalesOrderId,
    Guid LegalEntityId,
    Guid WarehouseId,
    string Status,
    DateOnly ShipDate,
    DateTimeOffset? ConfirmedAt,
    Guid? StockPostingId,
    string? StockPostingNumber,
    Guid? InvoiceId,
    string? InvoiceNumber,
    IReadOnlyList<DeliveryRequestLine> Lines,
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
    Guid? StockPostingId,
    string? StockPostingNumber,
    string? StockStatus,
    string? DispositionReference,
    bool AwaitingQualityDisposition,
    Guid? CreditNoteId,
    string? AccountingReference,
    IReadOnlyList<SalesReturnLine> Lines,
    int Version);

