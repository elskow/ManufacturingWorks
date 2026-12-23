using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;

public sealed record DefinitionRevisionIdsView(Guid? FormulaRevisionId, Guid? BomRevisionId, Guid? RoutingRevisionId);

public sealed record ProductionDefinition(Guid Id, int Version, string Code, string Name, Guid ItemId, Guid? LegalEntityId, Guid? FacilityId, string ProductionModel, string Status, Guid? ActiveRevisionId, IReadOnlyList<ProductionDefinitionRevision>? Revisions = null);

public sealed record ProductionDefinitionRevision(Guid Id, Guid DefinitionId, string RevisionCode, string Status, DateOnly EffectiveFrom, DateOnly? EffectiveTo, int Version, IReadOnlyList<ProductionDefinitionLine> Lines, IReadOnlyList<ProductionDefinitionOperation> Operations);

public sealed record ProductionDefinitionLine(Guid Id, int LineNumber, string LineType, Guid ItemId, QuantityValue Quantity, string Uom, string ScrapFactor, string IssuePolicy, string? PlannedYieldPercentage, string? OutputType, string? AllocationPercentage = null);

public sealed record ProductionDefinitionOperation(Guid Id, int Sequence, Guid WorkCenterId, int SetupMinutes, string RunTimeMinutesPerUnit, string? Instructions);

public sealed record WorkCenter(Guid Id, Guid LegalEntityId, Guid FacilityId, string Code, string Name, string Status, IReadOnlyList<WorkCenterRate> Rates, int Version);

public sealed record WorkCenterRate(Guid Id, Guid WorkCenterId, MoneyValue LaborRatePerHour, MoneyValue MachineRatePerHour, string OverheadPercentage, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

public sealed record WorkCenterCalendarDayView(int DayOfWeek, decimal CapacityMinutes);

public sealed record WorkCenterCalendarExceptionView(DateOnly Date, decimal CapacityMinutes, string? Note);

public sealed record WorkCenterCalendarDateView(DateOnly Date, int DayOfWeek, decimal CapacityMinutes, string Source);

public sealed record WorkCenterCalendarRange(
    Guid WorkCenterId,
    IReadOnlyList<WorkCenterCalendarDateView> Dates,
    IReadOnlyList<WorkCenterCalendarDayView>? Days,
    IReadOnlyList<WorkCenterCalendarExceptionView>? Exceptions);

public sealed record WorkCenterCalendar(
    Guid WorkCenterId,
    IReadOnlyList<WorkCenterCalendarDayView> Days,
    IReadOnlyList<WorkCenterCalendarExceptionView> Exceptions);

public sealed record CapacityRow(
    Guid WorkCenterId,
    string WorkCenterCode,
    DateOnly Date,
    decimal AvailableMinutes,
    decimal PlannedMinutes,
    decimal LaborMinutes,
    decimal MachineMinutes,
    decimal UtilizationPercent,
    bool Overloaded);

public sealed record CapacityReport(
    Guid LegalEntityId,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<CapacityRow> Rows);

public sealed record WorkCenterCapacityDay(DateOnly Date, decimal CapacityMinutes, string Source);

public sealed record WorkCenterLoadDay(DateOnly Date, decimal LoadMinutes, int OrderCount, bool Overloaded);

public sealed record WorkCenterCapacity(
    Guid WorkCenterId,
    string WorkCenterCode,
    string WorkCenterName,
    Guid LegalEntityId,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<WorkCenterCapacityDay> Capacities,
    IReadOnlyList<WorkCenterLoadDay> Loads,
    bool Overloaded);

public sealed record MaterialPlan(Guid Id, Guid LegalEntityId, string RunKey, DateOnly HorizonStart, DateOnly HorizonEnd, int BucketCount, string Status, int PlannedOrderCount, int PurchaseSuggestionCount, string PurchaseSuggestionStatus, string? PurchaseSuggestionFailureCode, string? PurchaseSuggestionFailureMessage, IReadOnlyList<string> WarningCodes, DateTimeOffset StartedAt, DateTimeOffset CompletedAt, IReadOnlyList<PlannedOrder> PlannedOrders, IReadOnlyList<MaterialPlanLine> Lines);

public sealed record PlannedOrder(Guid Id, Guid MaterialPlanId, Guid LegalEntityId, Guid ItemId, QuantityValue Quantity, DateOnly NeedDate, string? PeggedDemandDocument, string Action, string Status, Guid? ProductionOrderId, DefinitionRevisionIdsView? DefinitionRevisionIds, Guid? FacilityId, DateOnly? PlannedStart, DateOnly? PlannedFinish, int Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record MaterialPlanLine(Guid Id, Guid ItemId, DateOnly BucketStart, DateOnly BucketEnd, QuantityValue DemandQuantity, QuantityValue SupplyQuantity, QuantityValue NetRequirement, string Action, Guid? ProductionOrderId, Guid? PlannedOrderId, string? SourceReference, IReadOnlyList<string> DemandPegs, IReadOnlyList<string> SupplyPegs, DateOnly NeedDate);

public sealed record ProductionOrder(Guid Id, int Version, string OrderNumber, Guid LegalEntityId, Guid FacilityId, Guid OutputItemId, QuantityValue PlannedQuantity, string ProductionModel, DefinitionRevisionIdsView? DefinitionRevisionIds, Guid DefinitionId, Guid DefinitionRevisionId, string RevisionCode, string Status, DateOnly PlannedStart, DateOnly PlannedFinish, QuantityValue OutputQuantity, QuantityValue ScrapQuantity, QuantityValue LossQuantity, string? Yield, Guid? ParentProductionOrderId, Guid? ParentLotId, Guid? OutputLotId, Guid? MaterialPlanId, string? CancellationReason, string? HoldReason, ProductionCostFacts? CostFacts, MoneyValue? VarianceValue, string? PostingReference, DateTimeOffset? ReleasedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ClosedAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<ProductionRequirement> MaterialRequirements, IReadOnlyList<ProductionOperation> Operations, IReadOnlyList<ProductionOrderOutputLine> OutputLines, Guid? SourceNonconformanceId = null, string? SourceNonconformanceNumber = null);

public sealed record ProductionOrderOutputLine(Guid ItemId, string Uom, string? PlannedYieldPercentage, string? OutputType, string? AllocationPercentage = null);

public sealed record ProductionRequirement(Guid Id, int LineNumber, Guid ItemId, QuantityValue RequiredQuantity, QuantityValue IssuedQuantity, QuantityValue ConsumedQuantity, QuantityValue OverConsumedQuantity, string ScrapFactor, string IssuePolicy, Guid? ReservationId, DateOnly? RequiredDate = null);

public sealed record ProductionOperation(Guid Id, int Sequence, Guid WorkCenterId, int SetupMinutes, string RunTimeMinutesPerUnit, QuantityValue PlannedQuantity, QuantityValue StartedQuantity, QuantityValue CompletedQuantity, QuantityValue RejectedQuantity, string Status, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, Guid? OperatorUserId);

public sealed record ProductionCostFacts(MoneyValue MaterialValue, MoneyValue LaborValue, MoneyValue MachineValue, MoneyValue OverheadValue, MoneyValue WipValue, Guid ProductionOrderId = default, int OrderVersion = default, IReadOnlyList<ProductionOutputCost>? Outputs = null);

public sealed record ProductionOutputCost(Guid ItemId, QuantityValue Quantity, MoneyValue AllocatedValue);

public sealed record ProductionReport(Guid Id, Guid ProductionOrderId, string ReportType, string? ReportNumber, int? OperationSequence, Guid? WorkCenterId, QuantityValue? StartedQuantity, QuantityValue? CompletedQuantity, QuantityValue? RejectedQuantity, string? LaborRatePerHour, string? MachineRatePerHour, string? OverheadPercentage, decimal? LaborMinutes, decimal? MachineMinutes, MoneyValue? MovementValue, MoneyValue? ConsumptionValue, MoneyValue? LaborValue, MoneyValue? MachineValue, MoneyValue? OverheadValue, Guid ReportedBy, DateTimeOffset ReportedAt, DateTimeOffset CreatedAt, IReadOnlyList<ProductionReportConsumption> Consumptions, IReadOnlyList<ProductionReportOutput> Outputs, IReadOnlyList<ProductionScrapRecord> Scrap, bool Reversed = false, Guid? ReversalId = null, string? ReversalReason = null, DateTimeOffset? ReversedAt = null, string? ReversalMovementReference = null);

public sealed record ProductionReportConsumption(Guid Id, Guid MaterialLineId, int? OperationSequence, Guid ItemId, Guid? LotId, QuantityValue Quantity, QuantityValue PlannedQuantity, QuantityValue OverConsumptionQuantity, string? OverrideReason, string MovementReference);

public sealed record ProductionReportOutput(Guid Id, int LineNumber, Guid ItemId, Guid? LotId, Guid? SerialId, QuantityValue Quantity, string PlannedOutputPercentage, string YieldPercentage, string QualityStatus, string MovementReference, MoneyValue? AllocatedValue = null);

public sealed record ProductionScrapRecord(Guid Id, int OperationSequence, Guid ItemId, QuantityValue Quantity, string Kind, string ReasonCode, string? Note);

public sealed record ProductionReportReversal(Guid Id, Guid OriginalReportId, Guid ProductionOrderId, string Reason, string ReversalMovementReference, Guid CreatedBy, DateTimeOffset CreatedAt, int Version);

public sealed record MaterialReturnLine(Guid Id, Guid MaterialLineId, Guid ItemId, QuantityValue Quantity, decimal BaseQuantity, string BaseUom, Guid? LotId, Guid? SerialId, Guid WarehouseId, Guid StorageLocationId, string? Reason);

public sealed record MaterialReturn(Guid Id, Guid ProductionOrderId, string ReturnNumber, Guid LegalEntityId, string Reason, string MovementReference, Guid CreatedBy, DateTimeOffset CreatedAt, int Version, IReadOnlyList<MaterialReturnLine> Lines);

public sealed record ScrapHistory(Guid Id, Guid ProductionOrderId, Guid ReportId, string? ReportNumber, string ReportType, int OperationSequence, Guid ItemId, QuantityValue Quantity, string Kind, string ReasonCode, string? Note, Guid ReportedBy, DateTimeOffset ReportedAt, DateTimeOffset CreatedAt);
