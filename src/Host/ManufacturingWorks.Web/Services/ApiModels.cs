using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;

public sealed class ApiProblem
{
    public ApiProblem(string code, string detail, int status, IReadOnlyDictionary<string, string> fields)
    {
        Code = code;
        Detail = detail;
        Status = status;
        Fields = fields;
    }

    public string Code { get; }

    public string Detail { get; }

    public int Status { get; }

    public IReadOnlyDictionary<string, string> Fields { get; }

    public string Message => string.IsNullOrWhiteSpace(Detail) ? Code : Detail;
}

public sealed record ApiResponse(bool Ok, int Status, ApiProblem? Problem);

public sealed record ApiResponse<T>(bool Ok, int Status, T? Value, ApiProblem? Problem);

public sealed record PageMeta(string? NextCursor, bool HasMore);

public sealed record Page<T>(
    IReadOnlyList<T> Items,
    [property: System.Text.Json.Serialization.JsonPropertyName("page")] PageMeta Meta);

public sealed record SessionTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);

public sealed record SessionResponse(
    Guid Id,
    Guid UserId,
    string Scope,
    Guid? TenantId,
    Guid? MembershipId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset IdleExpiresAt,
    SessionTokens Tokens);

public sealed record Tenant(Guid Id, int Version, string LegalName, string CountryCode, string TimeZone, string BaseCurrency, string Status, DateTimeOffset ProvisionedAt);

public sealed record Organization(Guid Id, int Version, string Code, string Name, string Status);

public sealed record LegalEntity(Guid Id, int Version, Guid OrganizationId, string Code, string Name, string CountryCode, string TimeZone, string BaseCurrency, string Status);

public sealed record Address(string Line1, string? Line2, string City, string? PostalCode, string CountryCode);

public sealed record Facility(Guid Id, int Version, Guid LegalEntityId, string Code, string Name, Address? Address, string Status);

public sealed record Warehouse(Guid Id, int Version, Guid LegalEntityId, Guid? FacilityId, string Code, string Name, Guid? DefaultStorageLocationId, string Status);

public sealed record StorageLocation(Guid Id, int Version, Guid WarehouseId, string Code, string Name, bool IsDefault, string Status);

public sealed record Item(
    Guid Id,
    int Version,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    Guid? CategoryId,
    string TrackingPolicy,
    bool ExpiryRequired,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ItemCompanySettings(Guid ItemId, Guid LegalEntityId, bool Purchasable, bool Sellable, bool StockManaged, string? DefaultTaxCode, int Version);

public sealed record ItemRead(Item Item, ItemCompanySettings? Settings);

public sealed record Uom(Guid Id, int Version, string Code, string Name, bool IsActive);

public sealed record UomConversion(Guid Id, Guid ItemId, string FromUom, string ToUom, string Factor, int Version);

public sealed record ItemCategory(Guid Id, int Version, string Code, string Name, Guid? ParentCategoryId, bool IsActive);

public sealed record QuantityValue(string Value, string Uom)
{
    public decimal Amount => decimal.Parse(Value, CultureInfo.InvariantCulture);
}

public sealed record MoneyValue(string Amount, string Currency)
{
    public decimal AmountValue => decimal.Parse(Amount, CultureInfo.InvariantCulture);
}

public sealed record DocumentRef(string Module, string DocumentType, Guid DocumentId, string? DocumentNumber, int? Version);

public sealed record StockAvailabilityRow(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue OnHand,
    QuantityValue Reserved,
    QuantityValue QualityHeld,
    QuantityValue Blocked,
    QuantityValue InTransit,
    QuantityValue Available);

public sealed record StockBalanceRow(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue Quantity,
    MoneyValue UnitCost,
    MoneyValue Value);

public sealed record StockLedgerEntry(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue Quantity,
    MoneyValue UnitCost,
    MoneyValue Value,
    DocumentRef Source,
    DateTimeOffset OccurredAt,
    Guid ActorUserId,
    Guid EventId,
    Guid? ReversalOf);

public sealed record StockTransfer(
    Guid Id,
    string Reference,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity,
    string StockStatus,
    Guid FromWarehouseId,
    Guid FromStorageLocationId,
    Guid ToWarehouseId,
    Guid ToStorageLocationId,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ReceivedAt,
    Guid IssueMovementId,
    Guid? ReceiptMovementId,
    int Version);

public sealed record StockAdjustment(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue QuantityDelta,
    MoneyValue ValueDelta,
    string ReasonCode,
    Guid? EvidenceAttachmentId,
    Guid? ApprovalInstanceId,
    Guid? ReversalOf,
    DateTimeOffset? PostedAt,
    Guid ActorUserId,
    Guid MovementId);

public sealed record Reservation(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity,
    QuantityValue ReleasedQuantity,
    string Status,
    DocumentRef DemandRef,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    int Version);


public sealed record Department(Guid Id, int Version, Guid LegalEntityId, Guid? FacilityId, string Code, string Name, string? CostCenterCode, string Status, DateTimeOffset CreatedAt);

public sealed record BusinessPartner(Guid Id, string Code, string Name, string CountryCode, bool IsActive, bool HasCustomerProfile, bool HasSupplierProfile, int Version, bool IsCustomer, bool IsSupplier);

public sealed record CustomerProfile(Guid PartnerId, Guid LegalEntityId, decimal? CreditLimit, Guid? PaymentTermId, string? PaymentTermCode, string? TaxCode, bool IsActive, int Version, DateOnly? DueDatePreview);

public sealed record SupplierProfile(Guid PartnerId, Guid LegalEntityId, Guid? PaymentTermId, string? PaymentTermCode, bool IsActive, int Version);

public sealed record PartnerAddress(Guid Id, string Role, Guid LegalEntityId, string Line1, string? Line2, string City, string? PostalCode, string CountryCode, bool IsDefault, bool IsDefaultBilling, bool IsDefaultShipping);

public sealed record PartnerContact(Guid Id, string Name, string? Email, string? Phone, string? Role);

public sealed record TaxRegistration(Guid Id, string CountryCode, string TaxType, string Number);

public sealed record PaymentTerms(Guid Id, string Code, string Name, int NetDays, int? DiscountDays, decimal? DiscountPercent, string DueDateRule, bool IsActive);

public sealed record PurchaseRequisition(Guid Id, int Version, string DocumentNumber, Guid LegalEntityId, Guid DepartmentId, Guid RequesterId, string Status, DateOnly RequiredDate, string Source, string? PeggedDemandRef, MoneyValue EstimatedTotal, Guid? ApprovalInstanceId, string? RejectionReason, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<PurchaseRequisitionLine> Lines);

public sealed record PurchaseRequisitionLine(Guid Id, int LineNumber, Guid ItemId, QuantityValue Quantity, MoneyValue EstimatedUnitPrice, DateOnly NeedDate, string? PeggedDemandRef);

public sealed record PurchaseOrder(Guid Id, int Version, string DocumentNumber, string Status, Guid LegalEntityId, Guid SupplierId, string Currency, PurchaseOrderSource Source, string? PaymentTermsCode, DateOnly PromisedDate, MoneyValue OrderedTotal, Guid? ApprovalInstanceId, DateTimeOffset? IssuedAt, DateTimeOffset? ClosedAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<PurchaseOrderLine> Lines);

public sealed record PurchaseOrderSource(string Type, Guid DocumentId, string? DocumentNumber);

public sealed record PurchaseOrderLine(Guid Id, int LineNumber, Guid ItemId, string Uom, string TaxCode, QuantityValue OrderedQuantity, QuantityValue ReceivedQuantity, QuantityValue InvoicedQuantity, QuantityValue CancelledQuantity, QuantityValue WaivedQuantity, QuantityValue RemainingQuantity, MoneyValue UnitPrice, string PriceSource, DateOnly PromisedDate);

public sealed record GoodsReceipt(Guid Id, string Number, Guid LegalEntityId, Guid PurchaseOrderId, Guid WarehouseId, Guid StorageLocationId, DateTimeOffset ReceivedAt, Guid ActorUserId, Guid StockPostingId, DateTimeOffset CreatedAt, IReadOnlyList<GoodsReceiptLine> Lines);

public sealed record GoodsReceiptLine(Guid Id, int LineNumber, Guid PurchaseOrderLineId, Guid ItemId, Guid? LotId, IReadOnlyList<Guid> SerialIds, QuantityValue Quantity, MoneyValue UnitCost, Guid StorageLocationId);

public sealed record PurchaseReturn(Guid Id, string DocumentNumber, Guid PurchaseOrderId, Guid PurchaseOrderLineId, string Status, QuantityValue Quantity, string ReasonCode, Guid StorageLocationId, Guid CreatedBy, DateTimeOffset CreatedAt);

public sealed record MatchResult(Guid PurchaseOrderId, Guid? SupplierInvoiceId, string Status, DateTimeOffset ComparedAt, IReadOnlyList<MatchResultLine> Lines);

public sealed record MatchResultLine(Guid PurchaseOrderLineId, string Status, QuantityValue OrderedQuantity, QuantityValue ReceivedQuantity, QuantityValue InvoicedQuantity, QuantityValue QuantityVariance, MoneyValue PriceVariance, MoneyValue AmountVariance, bool WithinTolerance);

public sealed record DeliveryPerformance(Guid SupplierId, Guid? LegalEntityId, DateOnly? FromDate, DateOnly? ToDate, DeliveryPerformanceTotals Totals, IReadOnlyList<DeliveryPerformanceLine> Lines);

public sealed record DeliveryPerformanceTotals(int OnTime, int Early, int Late, int TotalReceipts);

public sealed record DeliveryPerformanceLine(Guid PurchaseOrderId, Guid PurchaseOrderLineId, Guid ItemId, int OnTime, int Early, int Late);

public sealed record ProductionDefinition(Guid Id, int Version, string Code, string Name, Guid ItemId, Guid? LegalEntityId, Guid? FacilityId, string ProductionModel, string Status, Guid? ActiveRevisionId);

public sealed record WorkCenter(Guid Id, Guid LegalEntityId, Guid FacilityId, string Code, string Name, string Status, IReadOnlyList<WorkCenterRate> Rates, int Version);

public sealed record WorkCenterRate(Guid Id, Guid WorkCenterId, MoneyValue LaborRatePerHour, MoneyValue MachineRatePerHour, string OverheadPercentage, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

public sealed record MaterialPlan(Guid Id, Guid LegalEntityId, string RunKey, DateOnly HorizonStart, DateOnly HorizonEnd, int BucketCount, string Status, int PlannedOrderCount, int PurchaseSuggestionCount, IReadOnlyList<string> WarningCodes, DateTimeOffset StartedAt, DateTimeOffset CompletedAt, IReadOnlyList<MaterialPlanLine> Lines);

public sealed record MaterialPlanLine(Guid Id, Guid ItemId, DateOnly BucketStart, DateOnly BucketEnd, QuantityValue DemandQuantity, QuantityValue SupplyQuantity, QuantityValue NetRequirement, string Action, Guid? ProductionOrderId, string? SourceReference, DateOnly NeedDate);

public sealed record ProductionOrder(Guid Id, int Version, string OrderNumber, Guid LegalEntityId, Guid FacilityId, Guid OutputItemId, QuantityValue PlannedQuantity, string ProductionModel, Guid DefinitionId, Guid DefinitionRevisionId, string RevisionCode, string Status, DateOnly PlannedStart, DateOnly PlannedFinish, QuantityValue OutputQuantity, QuantityValue ScrapQuantity, QuantityValue LossQuantity, string? Yield, Guid? ParentProductionOrderId, Guid? ParentLotId, Guid? OutputLotId, Guid? MaterialPlanId, string? CancellationReason, ProductionCostFacts? CostFacts, MoneyValue? VarianceValue, string? PostingReference, DateTimeOffset? ReleasedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ClosedAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<ProductionRequirement> MaterialRequirements, IReadOnlyList<ProductionOperation> Operations);

public sealed record ProductionRequirement(Guid Id, int LineNumber, Guid ItemId, QuantityValue RequiredQuantity, QuantityValue IssuedQuantity, QuantityValue ConsumedQuantity, QuantityValue OverConsumedQuantity, string ScrapFactor, string IssuePolicy);

public sealed record ProductionOperation(Guid Id, int Sequence, Guid WorkCenterId, int SetupMinutes, string RunTimeMinutesPerUnit, QuantityValue PlannedQuantity, QuantityValue StartedQuantity, QuantityValue CompletedQuantity, QuantityValue RejectedQuantity, string Status);

public sealed record ProductionCostFacts(MoneyValue MaterialValue, MoneyValue LaborValue, MoneyValue MachineValue, MoneyValue OverheadValue, MoneyValue WipValue);

public sealed record ProductionReport(Guid Id, Guid ProductionOrderId, string ReportType, string? ReportNumber, int? OperationSequence, Guid? WorkCenterId, QuantityValue? StartedQuantity, QuantityValue? CompletedQuantity, QuantityValue? RejectedQuantity, Guid ReportedBy, DateTimeOffset ReportedAt, DateTimeOffset CreatedAt);

public sealed record Account(Guid Id, string Code, string Name, Guid LegalEntityId, string Type, string NormalBalance, string? ControlRole, bool Active, int Version);


public sealed record PostingRule(Guid Id, Guid LegalEntityId, string SourceEventType, int ActiveVersion, Guid ActiveVersionId, int Version);

public sealed record PostingRuleVersion(Guid Id, Guid PostingRuleId, int Version, Guid LegalEntityId, string SourceEventType, string DebitAccountCode, string CreditAccountCode, string? ControlAccountCode, bool Active, DateTimeOffset CreatedAt);

public sealed record FiscalPeriod(Guid Id, Guid LegalEntityId, string PeriodMonth, string Status, Guid? ClosedBy, DateTimeOffset? ClosedAt, int Version);

public sealed record JournalEntry(Guid Id, Guid LegalEntityId, Guid FiscalPeriodId, string DocumentNumber, string Status, int? PostingRuleVersion, DocumentRef Source, DateOnly EntryDate, string Currency, string? Reason, IReadOnlyList<JournalLine> Lines, MoneyValue TotalDebit, MoneyValue TotalCredit, Guid? ReversesEntryId, string? CorrelationId, DateTimeOffset? PostedAt, int Version);

public sealed record JournalLine(string AccountCode, MoneyValue Debit, MoneyValue Credit, Dictionary<string, string> Dimensions, string? Description);

public sealed record AuditRecord(
    Guid Id,
    Guid? TenantId,
    Guid? LegalEntityId,
    Guid? ActorUserId,
    string ScopeType,
    Guid? ScopeId,
    string EntityType,
    Guid EntityId,
    string Action,
    System.Text.Json.JsonElement? Before,
    System.Text.Json.JsonElement? After,
    string CorrelationId,
    DateTimeOffset OccurredAt);

public static class ApiJson
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
