namespace ManufacturingWorks.Reporting;

internal sealed record QuantityValue(string Value, string Uom);

internal sealed record MoneyValue(string Amount, string Currency);

internal sealed record ReportDocumentRef(
    string Module,
    string DocumentType,
    Guid DocumentId,
    string? DocumentNumber);

internal sealed record InventoryBalanceRow(
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    Guid? ItemCategoryId,
    string Uom,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid StorageLocationId,
    string StorageLocationCode,
    string StorageLocationName,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    QuantityValue OnHand,
    QuantityValue Reserved,
    QuantityValue QualityHold,
    QuantityValue Blocked,
    QuantityValue InTransit,
    QuantityValue Scrap,
    MoneyValue UnitCost,
    MoneyValue Value,
    DateOnly? LastReceiptDate);

internal sealed record StockStatusTotal(
    string Status,
    int RowCount,
    QuantityValue Quantity,
    MoneyValue Value);

internal sealed record InventoryBalanceReport(
    ReportEnvelope Envelope,
    IReadOnlyList<InventoryBalanceRow> Rows,
    IReadOnlyList<StockStatusTotal> TotalsByStatus,
    MoneyValue TotalValue,
    StockAgingReconciliation Reconciliation);

internal sealed record InventoryMovementRow(
    Guid MovementId,
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid StorageLocationId,
    string StorageLocationCode,
    string StorageLocationName,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    string MovementType,
    string Direction,
    string SourceModule,
    string SourceType,
    Guid SourceId,
    string DocumentNumber,
    ReportDocumentRef DocumentRef,
    QuantityValue Quantity,
    MoneyValue Value,
    QuantityValue RunningBalance,
    DateTimeOffset OccurredAt,
    DateTimeOffset PostedAt);

internal sealed record InventoryMovementReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<InventoryMovementRow> Rows);

internal sealed record StockAgingRow(
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    Guid? ItemCategoryId,
    string Uom,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid StorageLocationId,
    string StorageLocationCode,
    string StorageLocationName,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    QuantityValue Quantity,
    MoneyValue Value,
    DateOnly? LastReceiptDate,
    int DaysSinceReceipt,
    string Bucket);

internal sealed record StockAgingBucket(
    string Bucket,
    int StockKeyCount,
    QuantityValue Quantity,
    MoneyValue Value);

internal sealed record StockAgingReconciliation(
    MoneyValue ValuationTotal,
    MoneyValue ControlBalance,
    MoneyValue Difference,
    bool Reconciled,
    string? Code,
    string Source);

internal sealed record StockAgingReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<StockAgingRow> Rows,
    IReadOnlyList<StockAgingBucket> Buckets,
    StockAgingReconciliation Reconciliation);

internal sealed record LotGenealogyLot(
    Guid LotId,
    string Code,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    QuantityValue Quantity,
    string StockStatus,
    string SourceModule,
    string SourceType,
    Guid SourceId);

internal sealed record LotGenealogyLink(
    string Direction,
    int Depth,
    Guid LotId,
    string LotCode,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    QuantityValue Quantity,
    string SourceModule,
    string SourceType,
    Guid SourceId,
    Guid? ProductionOrderId,
    DateTimeOffset CreatedAt);

internal sealed record LotGenealogyReport(
    ReportEnvelope Envelope,
    LotGenealogyLot? Lot,
    IReadOnlyList<LotGenealogyLink> Parents,
    IReadOnlyList<LotGenealogyLink> Children,
    bool Truncated,
    int MaxDepthReached,
    bool CycleDetected,
    int MaxDepthLimit);

internal sealed record StockCardRow(
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid StorageLocationId,
    string StorageLocationCode,
    string StorageLocationName,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string? SerialCode,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    QuantityValue OpeningQuantity,
    MoneyValue OpeningValue,
    QuantityValue InQuantity,
    MoneyValue InValue,
    QuantityValue OutQuantity,
    MoneyValue OutValue,
    QuantityValue ClosingQuantity,
    MoneyValue ClosingValue,
    int DocumentCount,
    IReadOnlyList<ReportDocumentRef> Documents);

internal sealed record StockCardReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<StockCardRow> Rows);

internal sealed record ExpiringLotRow(
    Guid LegalEntityId,
    Guid LotId,
    string LotCode,
    DateTimeOffset ExpiresAt,
    DateOnly ExpiryDate,
    int DaysToExpiry,
    bool Expired,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid StorageLocationId,
    string StorageLocationCode,
    string StorageLocationName,
    Guid? SerialId,
    string? SerialCode,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    QuantityValue Quantity,
    MoneyValue Value);

internal sealed record ExpiringLotReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    int WithinDays,
    IReadOnlyList<ExpiringLotRow> Rows);

internal sealed record BelowMinimumStockRow(
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    Guid? ItemCategoryId,
    string Uom,
    QuantityValue OnHandQuantity,
    QuantityValue SafetyStockQuantity,
    QuantityValue ShortfallQuantity,
    decimal? ShortfallPercentage);

internal sealed record BelowMinimumStockReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<BelowMinimumStockRow> Rows);

internal sealed record DeadStockRow(
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    Guid? ItemCategoryId,
    string Uom,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid StorageLocationId,
    string StorageLocationCode,
    string StorageLocationName,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string? SerialCode,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    QuantityValue Quantity,
    MoneyValue Value,
    DateTimeOffset LastMovementAt,
    DateOnly LastMovementDate,
    int DaysSinceLastMovement);

internal sealed record DeadStockReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    int MinDays,
    IReadOnlyList<DeadStockRow> Rows);

internal sealed record CountVarianceRow(
    Guid LegalEntityId,
    Guid CycleCountId,
    string CountNumber,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    Guid StorageLocationId,
    string StorageLocationCode,
    string StorageLocationName,
    DateTimeOffset CountedAt,
    DateTimeOffset? PostedAt,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string? SerialCode,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    QuantityValue ProjectedQuantity,
    QuantityValue CountedQuantity,
    QuantityValue DifferenceQuantity,
    Guid? AdjustmentId);

internal sealed record CountVarianceReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<CountVarianceRow> Rows);

internal sealed record ProcurementSpendRow(
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    string Currency,
    MoneyValue OrderedValue,
    MoneyValue ReceivedValue);

internal sealed record ProcurementSpendReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<ProcurementSpendRow> Rows);

internal sealed record SupplierPerformanceRow(
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    int ReceiptCount,
    int OnTimeCount,
    decimal? OnTimePercentage,
    decimal? AverageDaysLate,
    string? Reason);

internal sealed record SupplierPerformanceReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    KpiDefinition Kpi,
    IReadOnlyList<SupplierPerformanceRow> Rows);

internal sealed record OpenPurchaseOrderRow(
    Guid LegalEntityId,
    Guid PurchaseOrderId,
    string DocumentNumber,
    string Status,
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    Guid PurchaseOrderLineId,
    int LineNumber,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    QuantityValue OrderedQuantity,
    QuantityValue ReceivedQuantity,
    QuantityValue InvoicedQuantity,
    QuantityValue OpenQuantity,
    MoneyValue UnitPrice,
    MoneyValue OpenValue,
    DateOnly PromisedDate,
    int DaysOverdue,
    string DeliveryState);

internal sealed record OpenPurchaseOrderReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<OpenPurchaseOrderRow> Rows);

internal sealed record SalesFulfillmentRow(
    Guid LegalEntityId,
    Guid SalesOrderId,
    string SalesOrderNumber,
    Guid SalesOrderLineId,
    int LineNumber,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Status,
    QuantityValue Ordered,
    QuantityValue Reserved,
    QuantityValue Delivered,
    QuantityValue Invoiced,
    int? LeadTimeDays);

internal sealed record SalesFulfillmentReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<SalesFulfillmentRow> Rows);

internal sealed record SalesMarginRow(
    Guid LegalEntityId,
    Guid SalesOrderId,
    string OrderNumber,
    Guid DeliveryRequestId,
    string DeliveryNumber,
    Guid CustomerId,
    string CustomerCode,
    string CustomerName,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    DateOnly DeliveryDate,
    QuantityValue Quantity,
    MoneyValue Revenue,
    MoneyValue Cost,
    MoneyValue Margin,
    decimal? MarginPercentage);

internal sealed record SalesMarginReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<SalesMarginRow> Rows);

internal sealed record OutstandingInvoiceRow(
    Guid LegalEntityId,
    Guid CustomerInvoiceId,
    Guid CustomerId,
    string CustomerCode,
    string CustomerName,
    string DocumentNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string Currency,
    string Status,
    int DaysOverdue,
    MoneyValue GrossAmount,
    MoneyValue OpenAmount);

internal sealed record OutstandingInvoiceReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<OutstandingInvoiceRow> Rows);

internal sealed record ApAgingRow(
    Guid LegalEntityId,
    Guid SupplierInvoiceId,
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    string DocumentNumber,
    string SupplierInvoiceNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string Currency,
    string Status,
    int DaysOverdue,
    MoneyValue GrossAmount,
    MoneyValue OpenAmount);

internal sealed record ApAgingReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<ApAgingRow> Rows);

internal sealed record ProductionOutputRow(
    Guid LegalEntityId,
    Guid ProductionOrderId,
    string OrderNumber,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string? SerialCode,
    string Uom,
    string Status,
    QuantityValue PlannedQuantity,
    QuantityValue ActualQuantity,
    QuantityValue ScrapQuantity,
    decimal? YieldPercentage,
    DateOnly PlannedStart,
    DateOnly PlannedFinish,
    DateTimeOffset? CompletedAt);

internal sealed record ProductionOutputReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    KpiDefinition Kpi,
    KpiDefinition ScrapKpi,
    int OpenOrders,
    decimal? YieldPercent,
    IReadOnlyList<ProductionOutputRow> Rows);

internal sealed record ProductionVarianceMaterialRow(
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    QuantityValue PlannedQuantity,
    QuantityValue ConsumedQuantity,
    QuantityValue Variance);

internal sealed record ProductionVarianceRow(
    Guid LegalEntityId,
    Guid ProductionOrderId,
    string OrderNumber,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Status,
    string MaterialUom,
    QuantityValue PlannedMaterialQuantity,
    QuantityValue ConsumedMaterialQuantity,
    QuantityValue MaterialVariance,
    QuantityValue PlannedOutputQuantity,
    QuantityValue ReportedOutputQuantity,
    QuantityValue OutputVariance,
    QuantityValue ScrapQuantity,
    MoneyValue MaterialCost,
    MoneyValue LaborCost,
    MoneyValue MachineCost,
    MoneyValue OverheadCost,
    MoneyValue WipValue,
    MoneyValue OutputValue,
    MoneyValue? VarianceValue,
    IReadOnlyList<ProductionVarianceMaterialRow> Materials);

internal sealed record ProductionVarianceReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    string ResidualWipTreatment,
    IReadOnlyList<ProductionVarianceRow> Rows);

internal sealed record ProductionScrapRow(
    Guid LegalEntityId,
    Guid ProductionOrderId,
    string OrderNumber,
    int OperationSequence,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    string Kind,
    string ReasonCode,
    int RecordCount,
    QuantityValue Quantity,
    decimal RatePercentage,
    DateTimeOffset LastRecordedAt);

internal sealed record ProductionScrapReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    KpiDefinition Kpi,
    IReadOnlyList<ProductionScrapRow> Rows);

internal sealed record QualityMetricRow(
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    int InspectionCount,
    int PassedInspectionCount,
    int FailedInspectionCount,
    int OpenInspectionCount,
    decimal? PassRatePercentage,
    int NonconformanceCount,
    int OpenNonconformanceCount,
    QuantityValue AffectedQuantity,
    QuantityValue RemainingQuantity,
    int CorrectiveActionCount,
    int OpenCorrectiveActionCount,
    int OverdueCorrectiveActionCount);

internal sealed record QualityMetricsReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<QualityMetricRow> Rows);

internal sealed record SupplierQualityRow(
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    int NonconformanceCount,
    int OpenNonconformanceCount,
    int CriticalCount,
    int MajorCount,
    int MinorCount,
    QuantityValue AffectedQuantity,
    QuantityValue RemainingQuantity);

internal sealed record SupplierQualityReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<SupplierQualityRow> Rows);

internal sealed record QualityReasonParetoRow(
    string ReasonCode,
    string Description,
    string Uom,
    int NonconformanceCount,
    int OpenNonconformanceCount,
    int ItemCount,
    QuantityValue AffectedQuantity,
    QuantityValue RemainingQuantity,
    decimal? SharePercentage);

internal sealed record QualityReasonParetoReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<QualityReasonParetoRow> Rows);

internal sealed record QualityDispositionOutcomeRow(
    string Decision,
    string TargetStatus,
    string Uom,
    int DispositionCount,
    int NonconformanceCount,
    QuantityValue Quantity);

internal sealed record QualityDispositionOutcomeReport(
    ReportEnvelope Envelope,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<QualityDispositionOutcomeRow> Rows);

internal sealed record CapaAgingRow(
    Guid LegalEntityId,
    Guid CorrectiveActionId,
    string ActionNumber,
    Guid OwnerId,
    string Status,
    DateOnly DueDate,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    int AgeDays,
    bool Overdue,
    int DaysOverdue,
    int NonconformanceCount,
    string NonconformanceNumbers);

internal sealed record CapaAgingReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<CapaAgingRow> Rows);

internal sealed record GroupFinancialRow(
    Guid LegalEntityId,
    string LegalEntityCode,
    string LegalEntityName,
    string Currency,
    MoneyValue InventoryValue,
    MoneyValue WorkInProgress,
    MoneyValue AccountsReceivable,
    MoneyValue AccountsPayable,
    MoneyValue Revenue);

internal sealed record GroupFinancialTotal(
    string Currency,
    MoneyValue InventoryValue,
    MoneyValue WorkInProgress,
    MoneyValue AccountsReceivable,
    MoneyValue AccountsPayable,
    MoneyValue Revenue);

internal sealed record GroupFinancialReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    DateOnly PeriodStart,
    IReadOnlyList<GroupFinancialRow> Rows,
    GroupFinancialTotal Total,
    bool Consolidation,
    string Eliminations);

internal sealed record IntercompanyPairRow(
    Guid SellerLegalEntityId,
    string SellerLegalEntityCode,
    Guid BuyerLegalEntityId,
    string BuyerLegalEntityCode,
    string Currency,
    MoneyValue IntercompanySales,
    MoneyValue IntercompanyPurchases,
    MoneyValue OpenReceivable,
    MoneyValue OpenPayable,
    MoneyValue ReceivablePayableElimination,
    MoneyValue UnmatchedReceivable,
    MoneyValue UnmatchedPayable,
    int LinkedSalesOrderCount,
    int LinkedPurchaseOrderCount);

internal sealed record IntercompanyReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<IntercompanyPairRow> Rows,
    bool Consolidation,
    string Eliminations);

internal sealed record GroupSummaryRow(
    Guid LegalEntityId,
    string LegalEntityCode,
    string LegalEntityName,
    string Currency,
    int ActiveItemCount,
    int OpenPurchaseOrderCount,
    int OpenSalesOrderCount,
    int ProductionOrdersInProgress,
    MoneyValue InventoryValue);

internal sealed record GroupSummaryReport(
    ReportEnvelope Envelope,
    IReadOnlyList<GroupSummaryRow> Rows);

internal sealed record FinancialStatementLine(
    Guid AccountId,
    string AccountCode,
    string AccountName,
    string AccountType,
    string NormalBalance,
    MoneyValue Debit,
    MoneyValue Credit,
    MoneyValue Balance,
    MoneyValue Amount,
    bool Excluded,
    string? ExclusionReason);

internal sealed record FinancialStatementSection(
    string Section,
    MoneyValue Amount);

internal sealed record FinancialStatementReport(
    ReportEnvelope Envelope,
    string Statement,
    DateOnly From,
    DateOnly To,
    string Basis,
    IReadOnlyList<FinancialStatementLine> Lines,
    IReadOnlyList<FinancialStatementSection> Sections,
    MoneyValue TotalDebit,
    MoneyValue TotalCredit,
    MoneyValue? NetAmount,
    string? PresentationCurrency,
    decimal? ExchangeRate);
