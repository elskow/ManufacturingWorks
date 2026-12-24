namespace ManufacturingWorks.Api.Demo;

internal sealed record DemoPageMeta(string? NextCursor, bool HasMore);

internal sealed record DemoPage<T>(List<T>? Items, DemoPageMeta? Page);

internal sealed record DemoSession(Guid Id, string? Scope, Guid? TenantId, DemoTokens? Tokens);

internal sealed record DemoTokens(string? AccessToken);

internal sealed record QuantityView(string Value, string Uom);

internal sealed record MoneyView(string Amount, string Currency);

internal sealed record ProvisioningResult(
    Guid TenantId,
    Guid OrganizationId,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid StorageLocationId);

internal sealed record LegalEntity(
    Guid Id,
    Guid OrganizationId,
    string Code,
    string Name,
    string CountryCode,
    string TimeZone,
    string BaseCurrency,
    string Status);

internal sealed record Facility(Guid Id, Guid LegalEntityId, string Code, string Name);

internal sealed record Warehouse(
    Guid Id,
    Guid LegalEntityId,
    Guid? FacilityId,
    string Code,
    string Name,
    Guid? DefaultStorageLocationId);

internal sealed record StorageLocation(Guid Id, Guid WarehouseId, string Code, bool IsDefault);

internal sealed record Department(Guid Id, Guid LegalEntityId, Guid? FacilityId, string Code);

internal sealed record InvitationCreated(
    Guid Id,
    string Email,
    string ScopeType,
    Guid ScopeId,
    string? Token,
    string Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt,
    Guid InvitedByUserId);

internal sealed record RoleAssignmentCreated(
    Guid Id,
    Guid MembershipId,
    Guid UserId,
    string RoleCode,
    string ScopeType,
    Guid? ScopeId,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset CreatedAt);

internal sealed record Membership(Guid Id, Guid UserId, string Email, string Status, List<string>? Roles);

internal sealed record Item(
    Guid Id,
    int Version,
    string Code,
    string Name,
    string ItemType,
    string BaseUom,
    string TrackingPolicy,
    bool IsActive);

internal sealed record ItemCategory(Guid Id, string Code, string Name);

internal sealed record Uom(Guid Id, string Code, string Name);

internal sealed record UomConversion(Guid Id, Guid ItemId, string FromUom, string ToUom, string Factor, int Version);

internal sealed record TaxRegistration(Guid Id, string CountryCode, string TaxType, string Number);

internal sealed record BusinessPartner(Guid Id, string Code, string Name, bool IsCustomer, bool IsSupplier);

internal sealed record TaxCode(Guid Id, Guid LegalEntityId, string Code, decimal Rate, string Kind, bool Active);

internal sealed record PaymentTerm(Guid Id, string Code, string Name, int NetDays);

internal sealed record FiscalPeriod(Guid Id, Guid LegalEntityId, string PeriodMonth, string Status);

internal sealed record DocumentSeries(Guid Id, Guid LegalEntityId, string Module, string DocumentType, int Year);

internal sealed record PurchaseRequisition(
    Guid Id,
    int Version,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid? DepartmentId,
    string Status,
    string? PeggedDemandRef,
    List<PurchaseRequisitionLine>? Lines);

internal sealed record PurchaseRequisitionLine(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityView Quantity,
    MoneyView EstimatedUnitPrice);

internal sealed record Rfq(
    Guid Id,
    int Version,
    string DocumentNumber,
    string Status,
    List<RfqLine>? Lines,
    List<SupplierQuotation>? Quotations);

internal sealed record RfqLine(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityView Quantity,
    Guid PurchaseRequisitionLineId);

internal sealed record SupplierQuotation(
    Guid Id,
    Guid SupplierQuotationId,
    Guid RfqLineId,
    Guid SupplierId,
    MoneyView UnitPrice,
    string Uom);

internal sealed record QuotationComparison(Guid RfqId, List<QuotationComparisonLine>? Lines);

internal sealed record QuotationComparisonLine(
    Guid RfqLineId,
    Guid ItemId,
    QuantityView Quantity,
    List<QuotationRanking>? Rankings);

internal sealed record QuotationRanking(
    Guid QuotationId,
    Guid SupplierId,
    MoneyView UnitPrice,
    int? Rank,
    bool Eligible);

internal sealed record PurchaseOrder(
    Guid Id,
    int Version,
    string DocumentNumber,
    string Status,
    Guid LegalEntityId,
    Guid SupplierId,
    string Currency,
    PurchaseOrderSource? Source,
    string? PaymentTermsCode,
    MoneyView OrderedTotal,
    Guid CreatedBy,
    List<PurchaseOrderLine>? Lines);

internal sealed record PurchaseReturn(
    Guid Id,
    string DocumentNumber,
    Guid PurchaseOrderId,
    Guid PurchaseOrderLineId,
    string Status,
    QuantityView Quantity,
    string ReasonCode,
    Guid StorageLocationId,
    string? AccountingReference);

internal sealed record PurchaseOrderSource(string? Type, Guid DocumentId, string? DocumentNumber);

internal sealed record PurchaseOrderLine(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    string Uom,
    string TaxCode,
    QuantityView OrderedQuantity,
    QuantityView ReceivedQuantity,
    QuantityView InvoicedQuantity,
    QuantityView RemainingQuantity,
    MoneyView UnitPrice);

internal sealed record GoodsReceipt(
    Guid Id,
    string Number,
    Guid PurchaseOrderId,
    Guid WarehouseId,
    Guid? StorageLocationId,
    List<GoodsReceiptLine>? Lines);

internal sealed record GoodsReceiptLine(
    Guid Id,
    int LineNumber,
    Guid PurchaseOrderLineId,
    Guid ItemId,
    Guid? LotId,
    QuantityView Quantity);

internal sealed record WorkCenter(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    Guid FacilityId,
    string Code,
    string Name,
    List<WorkCenterRate>? Rates);

internal sealed record WorkCenterRate(Guid Id, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

internal sealed record ProductionDefinition(
    Guid Id,
    int Version,
    string Code,
    string Name,
    Guid ItemId,
    string ProductionModel,
    string Status,
    Guid? ActiveRevisionId,
    List<ProductionDefinitionRevision>? Revisions);

internal sealed record ProductionDefinitionRevision(
    Guid Id,
    string RevisionCode,
    string Status,
    int Version);

internal sealed record ProductionOrder(
    Guid Id,
    int Version,
    string OrderNumber,
    string Status,
    Guid LegalEntityId,
    Guid FacilityId,
    Guid OutputItemId,
    QuantityView PlannedQuantity,
    string ProductionModel,
    Guid DefinitionRevisionId,
    DateOnly PlannedStart,
    DateOnly PlannedFinish,
    QuantityView OutputQuantity,
    Guid? OutputLotId,
    List<ProductionOrderMaterial>? MaterialRequirements,
    List<ProductionOrderOperation>? Operations);

internal sealed record ProductionOrderMaterial(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityView RequiredQuantity,
    QuantityView IssuedQuantity,
    QuantityView ConsumedQuantity);

internal sealed record ProductionOrderOperation(
    Guid Id,
    int Sequence,
    Guid WorkCenterId,
    QuantityView PlannedQuantity,
    QuantityView CompletedQuantity,
    QuantityView RejectedQuantity);

internal sealed record ProductionReport(Guid Id, List<ProductionReportOutput>? Outputs, List<ProductionReportConsumption>? Consumptions = null);

internal sealed record ProductionReportConsumption(
    Guid Id,
    Guid MaterialLineId,
    Guid ItemId,
    Guid? LotId,
    QuantityView Quantity);

internal sealed record ProductionReportOutput(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    Guid? LotId,
    QuantityView Quantity);

internal sealed record InspectionPlan(
    Guid Id,
    string PlanNumber,
    Guid ItemId,
    Guid LegalEntityId,
    string SourceType,
    string Status,
    Guid CurrentRevisionId,
    int Version);

internal sealed record Inspection(
    Guid Id,
    string InspectionNumber,
    Guid InspectionPlanId,
    Guid PlanRevisionId,
    string SourceType,
    string SourceEventId,
    Guid? SourceDocumentId,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    QuantityView? Quantity,
    string Status,
    List<InspectionResultView>? Results,
    int Version);

internal sealed record InspectionResultView(
    Guid Id,
    string CharacteristicCode,
    string? MeasuredValue,
    string? Uom,
    bool Passed,
    DateTimeOffset RecordedAt);

internal sealed record Nonconformance(
    Guid Id,
    string NonconformanceNumber,
    Guid ItemId,
    Guid LegalEntityId,
    Guid? InspectionId,
    Guid? LotId,
    QuantityView QuantityAffected,
    QuantityView RemainingQuantity,
    string ReasonCode,
    string Status,
    int Version);

internal sealed record CorrectiveAction(
    Guid Id,
    string ActionNumber,
    Guid LegalEntityId,
    Guid OwnerId,
    DateOnly DueDate,
    string Status,
    string? RootCause,
    string? ActionTaken,
    string? VerificationNote,
    List<Guid>? NonconformanceIds,
    DateTimeOffset? ClosedAt,
    int Version);

internal sealed record Quotation(
    Guid Id,
    string QuotationNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    string Status,
    DateOnly QuotationDate,
    DateOnly ValidityEndDate,
    MoneyView TotalAmount,
    int Version);

internal sealed record SalesOrder(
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
    List<SalesOrderLine>? Lines,
    int Version);

internal sealed record SalesOrderLine(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    Guid WarehouseId,
    Guid? StorageLocationId,
    Guid? LotId,
    string Uom,
    QuantityView OrderedQuantity,
    QuantityView ReservedQuantity,
    QuantityView DeliveredQuantity,
    QuantityView InvoicedQuantity,
    QuantityView CancelledQuantity,
    MoneyView UnitPrice);

internal sealed record DeliveryRequest(
    Guid Id,
    string DeliveryRequestNumber,
    Guid SalesOrderId,
    string Status,
    DateOnly ShipDate,
    string? InvoiceNumber,
    List<DeliveryRequestLine>? Lines,
    int Version);

internal sealed record DeliveryRequestLine(
    Guid Id,
    int LineNumber,
    Guid SalesOrderLineId,
    Guid ItemId,
    Guid? LotId,
    Guid StorageLocationId,
    QuantityView RequestedQuantity,
    QuantityView DeliveredQuantity);

internal sealed record SalesReturn(
    Guid Id,
    string ReturnNumber,
    Guid SalesOrderId,
    Guid DeliveryRequestId,
    string Status,
    List<SalesReturnLine>? Lines,
    int Version);

internal sealed record SalesReturnLine(
    Guid Id,
    int LineNumber,
    Guid SalesOrderLineId,
    Guid DeliveryRequestLineId,
    Guid ItemId,
    Guid? LotId,
    QuantityView Quantity);

internal sealed record CustomerInvoice(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    MoneyView OutstandingAmount,
    int Version);

internal sealed record CustomerCreditNote(
    Guid Id,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid CorrectsInvoiceId,
    DateOnly CreditDate,
    string Currency,
    string Reason,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    int Version);

internal sealed record SupplierInvoice(
    Guid Id,
    string DocumentNumber,
    string SupplierInvoiceNumber,
    Guid SupplierId,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    MoneyView OutstandingAmount,
    int Version);

internal sealed record CustomerReceipt(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    string BankAccountCode,
    string Currency,
    string Status,
    MoneyView ReceivedAmount,
    int Version);

internal sealed record SupplierPayment(
    Guid Id,
    string DocumentNumber,
    Guid SupplierId,
    string BankAccountCode,
    string Currency,
    string Status,
    MoneyView PaidAmount,
    int Version);

internal sealed record BankStatement(
    Guid Id,
    Guid LegalEntityId,
    string BankAccountCode,
    string Currency,
    MoneyView OpeningBalance,
    MoneyView ClosingBalance,
    string Status,
    int UnmatchedLineCount,
    int Version,
    List<BankStatementLine>? Lines);

internal sealed record BankStatementLine(
    Guid Id,
    string Direction,
    MoneyView Amount,
    string MatchStatus);

internal sealed record ItemReadView(Item? Item, ItemSettingsView? Settings);

internal sealed record ItemSettingsView(
    Guid ItemId,
    Guid LegalEntityId,
    bool Purchasable,
    bool Sellable,
    bool StockManaged,
    string? DefaultTaxCode,
    int Version);

internal sealed record PartnerProfile(Guid PartnerId, Guid LegalEntityId, int Version);

internal sealed record StockBalance(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityView Quantity,
    MoneyView AverageCost,
    MoneyView Value);

internal sealed record Lot(Guid Id, Guid ItemId, string Code);

internal sealed record CycleCount(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid StorageLocationId,
    string Status,
    DateTimeOffset CountedAt,
    List<CycleCountLine>? Lines,
    int Version);

internal sealed record CycleCountLine(
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityView ProjectedQuantity,
    QuantityView CountedQuantity,
    QuantityView DifferenceQuantity,
    Guid? AdjustmentId);

internal sealed record StockTransfer(
    Guid Id,
    string Reference,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity,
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
