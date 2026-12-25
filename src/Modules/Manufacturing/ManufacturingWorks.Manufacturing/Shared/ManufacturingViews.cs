namespace ManufacturingWorks.Manufacturing;

internal sealed record CreateProductionDefinitionRequest(
    Guid? LegalEntityId,
    Guid ItemId,
    string? Code,
    string? Name,
    string? ProductionModel,
    Guid? FacilityId);

internal sealed record UpdateProductionDefinitionRequest(
    string? Code,
    string? Name);

internal sealed record CreateProductionDefinitionRevisionRequest(
    string? RevisionCode,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    IReadOnlyList<ProductionLinePayload>? Lines,
    IReadOnlyList<RoutingOperationPayload>? Operations);

internal sealed record ProductionLinePayload(
    string? LineType,
    Guid ItemId,
    QuantityPayload? Quantity,
    string? ScrapFactor,
    string? IssuePolicy,
    string? PlannedYieldPercentage,
    string? OutputType,
    string? AllocationPercentage = null);

internal sealed record RoutingOperationPayload(
    int Sequence,
    Guid WorkCenterId,
    int? SetupMinutes,
    string? RunTimeMinutesPerUnit,
    string? Instructions);

internal sealed record ActivateProductionRevisionRequest(Guid? RevisionId);

internal sealed record ProductionDefinitionView(
    Guid Id,
    int Version,
    string Code,
    string Name,
    Guid ItemId,
    Guid? LegalEntityId,
    Guid? FacilityId,
    string ProductionModel,
    string Status,
    Guid? ActiveRevisionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ProductionDefinitionRevisionView> Revisions);

internal sealed record ProductionDefinitionRevisionView(
    Guid Id,
    Guid DefinitionId,
    string RevisionCode,
    string Status,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    int Version,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? LockedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<BomLineView> Lines,
    IReadOnlyList<RoutingOperationView> Operations);

internal sealed record BomLineView(
    Guid Id,
    int LineNumber,
    string LineType,
    Guid ItemId,
    QuantityView Quantity,
    string Uom,
    string ScrapFactor,
    string IssuePolicy,
    string? PlannedYieldPercentage,
    string? OutputType,
    string? AllocationPercentage);

internal sealed record RoutingOperationView(
    Guid Id,
    int Sequence,
    Guid WorkCenterId,
    int SetupMinutes,
    string RunTimeMinutesPerUnit,
    string? Instructions);

internal sealed record CreateWorkCenterRequest(
    Guid LegalEntityId,
    Guid FacilityId,
    string? Code,
    string? Name);

internal sealed record CreateWorkCenterRateRequest(
    MoneyPayload? LaborRatePerHour,
    MoneyPayload? MachineRatePerHour,
    string? OverheadPercentage,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo);

internal sealed record UpdateWorkCenterRequest(
    string? Code,
    string? Name,
    Guid? FacilityId);

internal sealed record WorkCenterCalendarDaySetRequest(decimal CapacityMinutes);

internal sealed record WorkCenterCalendarExceptionSetRequest(decimal CapacityMinutes, string? Note);

internal sealed record WorkCenterView(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    Guid FacilityId,
    string Code,
    string Name,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<WorkCenterRateView> Rates);

internal sealed record WorkCenterRateView(
    Guid Id,
    Guid WorkCenterId,
    MoneyView LaborRatePerHour,
    MoneyView MachineRatePerHour,
    string OverheadPercentage,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo);

internal sealed record DefinitionRevisionIdsPayload(
    Guid? FormulaRevisionId,
    Guid? BomRevisionId,
    Guid? RoutingRevisionId);

internal sealed record FormulaDefinitionRevisionIdsView(Guid FormulaRevisionId);

internal sealed record DiscreteDefinitionRevisionIdsView(Guid BomRevisionId, Guid RoutingRevisionId);

internal sealed record CreateProductionOrderRequest(
    Guid LegalEntityId,
    Guid FacilityId,
    Guid OutputItemId,
    QuantityPayload? PlannedQuantity,
    string? ProductionModel,
    DefinitionRevisionIdsPayload? DefinitionRevisionIds,
    DateOnly? PlannedStart,
    DateOnly? PlannedFinish,
    Guid? DepartmentId = null);

internal sealed record ProductionOrderView(
    Guid Id,
    int Version,
    string OrderNumber,
    Guid LegalEntityId,
    Guid FacilityId,
    Guid OutputItemId,
    QuantityView PlannedQuantity,
    string ProductionModel,
    object DefinitionRevisionIds,
    Guid DefinitionId,
    Guid DefinitionRevisionId,
    string RevisionCode,
    string Status,
    DateOnly PlannedStart,
    DateOnly PlannedFinish,
    QuantityView OutputQuantity,
    QuantityView ScrapQuantity,
    QuantityView LossQuantity,
    string? Yield,
    Guid? ParentProductionOrderId,
    Guid? ParentLotId,
    Guid? OutputLotId,
    Guid? MaterialPlanId,
    Guid? SourceNonconformanceId,
    string? SourceNonconformanceNumber,
    string? CancellationReason,
    string? HoldReason,
    ProductionCostFactsView? CostFacts,
    MoneyView? VarianceValue,
    string? PostingReference,
    DateTimeOffset? ReleasedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? ClosedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ProductionOrderMaterialView> MaterialRequirements,
    IReadOnlyList<ProductionOrderOperationView> Operations,
    IReadOnlyList<ProductionOrderOutputLineView> OutputLines,
    Guid? DepartmentId);

internal sealed record ProductionOrderOutputLineView(
    Guid ItemId,
    string Uom,
    string? PlannedYieldPercentage,
    string? OutputType,
    string? AllocationPercentage);

internal sealed record ProductionCostFactsView(
    MoneyView MaterialValue,
    MoneyView LaborValue,
    MoneyView MachineValue,
    MoneyView OverheadValue,
    MoneyView WipValue,
    IReadOnlyList<ProductionOutputCostView> Outputs);

internal sealed record ProductionOutputCostView(
    Guid ItemId,
    QuantityView Quantity,
    MoneyView AllocatedValue);

internal sealed record ProductionOrderMaterialView(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    QuantityView RequiredQuantity,
    QuantityView IssuedQuantity,
    QuantityView ConsumedQuantity,
    QuantityView OverConsumedQuantity,
    string ScrapFactor,
    string IssuePolicy,
    Guid? ReservationId,
    DateOnly? RequiredDate);

internal sealed record ProductionOrderOperationView(
    Guid Id,
    int Sequence,
    Guid WorkCenterId,
    int SetupMinutes,
    string RunTimeMinutesPerUnit,
    QuantityView PlannedQuantity,
    QuantityView StartedQuantity,
    QuantityView CompletedQuantity,
    QuantityView RejectedQuantity,
    string Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    Guid? OperatorUserId);

internal sealed record ScrapHistoryView(
    Guid Id,
    Guid ProductionOrderId,
    Guid ReportId,
    string? ReportNumber,
    string ReportType,
    int OperationSequence,
    Guid ItemId,
    QuantityView Quantity,
    string Kind,
    string ReasonCode,
    string? Note,
    Guid ReportedBy,
    DateTimeOffset ReportedAt,
    DateTimeOffset CreatedAt);

internal sealed record MaterialIssueRequest(IReadOnlyList<MaterialIssueLinePayload>? Lines);

internal sealed record MaterialIssueLinePayload(
    Guid? MaterialLineId,
    Guid? ItemId,
    QuantityPayload? Quantity,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string? OverrideReason,
    string? LotCode = null,
    string? SerialCode = null);

internal sealed record ProductionReportRequest(
    int? OperationSequence,
    QuantityPayload? StartedQuantity,
    QuantityPayload? CompletedQuantity,
    QuantityPayload? RejectedQuantity,
    DateTimeOffset? ReportedAt,
    IReadOnlyList<ProductionOutputPayload>? Outputs,
    IReadOnlyList<ProductionScrapPayload>? Scrap,
    IReadOnlyList<ProductionScrapPayload>? Loss,
    IReadOnlyList<ProductionConsumptionPayload>? Consumptions,
    string? LaborMinutes = null,
    string? MachineMinutes = null,
    string? ReportedAtReason = null,
    string? ProgressOverrideReason = null);

internal sealed record ProductionConsumptionPayload(
    Guid? MaterialLineId,
    Guid? ItemId,
    int? OperationSequence,
    QuantityPayload? Quantity,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string? OverrideReason,
    string? LotCode = null,
    string? SerialCode = null);

internal sealed record ProductionOutputPayload(
    Guid ItemId,
    QuantityPayload? Quantity,
    string? PlannedOutputPercentage,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode = null,
    DateTimeOffset? LotExpiresAt = null,
    string? SerialCode = null);

internal sealed record ProductionScrapPayload(
    int OperationSequence,
    Guid ItemId,
    QuantityPayload? Quantity,
    string? ReasonCode,
    string? Note);

internal sealed record CreateReworkOrderRequest(
    Guid? ParentLotId,
    QuantityPayload? ReworkQuantity,
    Guid? DefinitionRevisionId,
    Guid? OutputLotId,
    DateOnly? PlannedStart,
    DateOnly? PlannedFinish,
    IReadOnlyList<int>? OperationSequences = null);

internal sealed record CancelProductionOrderRequest(string? Reason);

internal sealed record HoldProductionOrderRequest(string? Reason);


internal sealed record ProductionReportView(
    Guid Id,
    Guid ProductionOrderId,
    string ReportType,
    string? ReportNumber,
    int? OperationSequence,
    Guid? WorkCenterId,
    QuantityView? StartedQuantity,
    QuantityView? CompletedQuantity,
    QuantityView? RejectedQuantity,
    string? LaborRatePerHour,
    string? MachineRatePerHour,
    string? OverheadPercentage,
    decimal? LaborMinutes,
    decimal? MachineMinutes,
    MoneyView? MovementValue,
    MoneyView? ConsumptionValue,
    MoneyView? LaborValue,
    MoneyView? MachineValue,
    MoneyView? OverheadValue,
    Guid ReportedBy,
    DateTimeOffset ReportedAt,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ProductionReportConsumptionView> Consumptions,
    IReadOnlyList<ProductionReportOutputView> Outputs,
    IReadOnlyList<ScrapRecordView> Scrap,
    bool Reversed = false,
    Guid? ReversalId = null,
    string? ReversalReason = null,
    DateTimeOffset? ReversedAt = null,
    string? ReversalMovementReference = null);

internal sealed record ProductionReportConsumptionView(
    Guid Id,
    Guid MaterialLineId,
    int? OperationSequence,
    Guid ItemId,
    Guid? LotId,
    QuantityView Quantity,
    QuantityView PlannedQuantity,
    QuantityView OverConsumptionQuantity,
    string? OverrideReason,
    string MovementReference);

internal sealed record ProductionReportOutputView(
    Guid Id,
    int LineNumber,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity,
    string PlannedOutputPercentage,
    string YieldPercentage,
    string QualityStatus,
    string MovementReference,
    MoneyView? AllocatedValue = null);

internal sealed record ScrapRecordView(
    Guid Id,
    int OperationSequence,
    Guid ItemId,
    QuantityView Quantity,
    string Kind,
    string ReasonCode,
    string? Note);

internal sealed record ReverseProductionReportRequest(string? Reason);

internal sealed record ProductionReportReversalView(
    Guid Id,
    Guid OriginalReportId,
    Guid ProductionOrderId,
    string Reason,
    string ReversalMovementReference,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    int Version);

internal sealed record MaterialReturnLinePayload(
    Guid? MaterialLineId,
    decimal? Quantity,
    string? Uom,
    Guid? LotId,
    Guid? WarehouseId,
    Guid? StorageLocationId,
    string? Reason,
    Guid? SerialId = null);

internal sealed record CreateMaterialReturnRequest(
    IReadOnlyList<MaterialReturnLinePayload>? Lines,
    string? Reason);

internal sealed record MaterialReturnLineView(
    Guid Id,
    Guid MaterialLineId,
    Guid ItemId,
    QuantityView Quantity,
    decimal BaseQuantity,
    string BaseUom,
    Guid? LotId,
    Guid? SerialId,
    Guid WarehouseId,
    Guid StorageLocationId,
    string? Reason);

internal sealed record MaterialReturnView(
    Guid Id,
    Guid ProductionOrderId,
    string ReturnNumber,
    Guid LegalEntityId,
    string Reason,
    string MovementReference,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    int Version,
    IReadOnlyList<MaterialReturnLineView> Lines);

internal sealed record MaterialPlanDemandPayload(
    Guid ItemId,
    QuantityPayload? Quantity,
    DateOnly? NeedDate,
    string? SourceReference);

internal sealed record MaterialPlanSupplyPayload(
    Guid ItemId,
    QuantityPayload? Quantity,
    DateOnly? DueDate,
    string? SourceReference);

internal sealed record CreateMaterialPlanRequest(
    Guid LegalEntityId,
    string? RunKey,
    DateOnly? HorizonStart,
    DateOnly? HorizonEnd,
    IReadOnlyList<MaterialPlanDemandPayload>? Demand,
    IReadOnlyList<MaterialPlanSupplyPayload>? Supply);

internal sealed record MaterialPlanView(
    Guid Id,
    Guid LegalEntityId,
    string RunKey,
    DateOnly HorizonStart,
    DateOnly HorizonEnd,
    int BucketCount,
    string Status,
    int PlannedOrderCount,
    int PurchaseSuggestionCount,
    string PurchaseSuggestionStatus,
    string? PurchaseSuggestionFailureCode,
    string? PurchaseSuggestionFailureMessage,
    IReadOnlyList<string> WarningCodes,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    IReadOnlyList<PlannedOrderView> PlannedOrders,
    IReadOnlyList<MaterialPlanLineView> Lines);

internal sealed record MaterialPlanLineView(
    Guid Id,
    Guid ItemId,
    DateOnly BucketStart,
    DateOnly BucketEnd,
    QuantityView DemandQuantity,
    QuantityView SupplyQuantity,
    QuantityView NetRequirement,
    string Action,
    Guid? ProductionOrderId,
    Guid? PlannedOrderId,
    string? SourceReference,
    IReadOnlyList<string> DemandPegs,
    IReadOnlyList<string> SupplyPegs,
    DateOnly NeedDate);

internal sealed record PlannedOrderView(
    Guid Id,
    Guid MaterialPlanId,
    Guid LegalEntityId,
    Guid ItemId,
    QuantityView Quantity,
    DateOnly NeedDate,
    string? PeggedDemandDocument,
    string Action,
    string Status,
    Guid? ProductionOrderId,
    object? DefinitionRevisionIds,
    Guid? FacilityId,
    DateOnly? PlannedStart,
    DateOnly? PlannedFinish,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record ProductionDefinitionSnapshot(
    Guid DefinitionId,
    Guid RevisionId,
    string RevisionCode,
    string ProductionModel,
    IReadOnlyList<SnapshotLine> Lines,
    IReadOnlyList<SnapshotOperation> Operations);

internal sealed record SnapshotLine(
    string LineType,
    Guid ItemId,
    decimal QuantityPerParent,
    string Uom,
    decimal ScrapFactor,
    string IssuePolicy,
    decimal? PlannedYieldPercentage,
    string? OutputType,
    decimal? AllocationPercentage = null);

internal sealed record SnapshotOperation(
    int Sequence,
    Guid WorkCenterId,
    int SetupMinutes,
    decimal RunTimeMinutesPerUnit);

internal sealed record WorkCenterCalendarDayView(int DayOfWeek, decimal CapacityMinutes);

internal sealed record WorkCenterCalendarExceptionView(DateOnly Date, decimal CapacityMinutes, string? Note);

internal sealed record WorkCenterCalendarView(
    Guid WorkCenterId,
    IReadOnlyList<WorkCenterCalendarDayView> Days,
    IReadOnlyList<WorkCenterCalendarExceptionView> Exceptions);

internal sealed record WorkCenterCalendarDateView(
    DateOnly Date,
    int DayOfWeek,
    decimal CapacityMinutes,
    string Source);

internal sealed record WorkCenterCalendarRangeView(
    Guid WorkCenterId,
    IReadOnlyList<WorkCenterCalendarDateView> Dates,
    IReadOnlyList<WorkCenterCalendarDayView>? Days = null,
    IReadOnlyList<WorkCenterCalendarExceptionView>? Exceptions = null);

internal sealed record CapacityRowView(
    Guid WorkCenterId,
    string WorkCenterCode,
    DateOnly Date,
    decimal AvailableMinutes,
    decimal PlannedMinutes,
    decimal LaborMinutes,
    decimal MachineMinutes,
    decimal UtilizationPercent,
    bool Overloaded);

internal sealed record CapacityReportView(
    Guid LegalEntityId,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<CapacityRowView> Rows);

internal sealed record WorkCenterCapacityDayView(
    DateOnly Date,
    decimal CapacityMinutes,
    string Source);

internal sealed record WorkCenterLoadDayView(
    DateOnly Date,
    decimal LoadMinutes,
    int OrderCount,
    bool Overloaded);

internal sealed record WorkCenterCapacityView(
    Guid WorkCenterId,
    string WorkCenterCode,
    string WorkCenterName,
    Guid LegalEntityId,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<WorkCenterCapacityDayView> Capacities,
    IReadOnlyList<WorkCenterLoadDayView> Loads,
    bool Overloaded);

internal sealed record RescheduleProductionOrderRequest(
    DateOnly? PlannedStart,
    DateOnly? PlannedFinish);

internal sealed record ProductionCostRollupMaterialView(
    int LineNumber,
    Guid ItemId,
    QuantityView RequiredQuantity,
    QuantityView BaseRequiredQuantity,
    string ScrapFactor,
    MoneyView? UnitCost,
    string? CostSource,
    MoneyView ExtendedCost,
    bool MissingCost);

internal sealed record ProductionCostRollupOperationView(
    int Sequence,
    Guid WorkCenterId,
    string WorkCenterCode,
    int SetupMinutes,
    string RunTimeMinutesPerUnit,
    string TotalMinutes,
    MoneyView LaborCost,
    MoneyView MachineCost,
    MoneyView OverheadCost,
    MoneyView TotalCost,
    bool MissingRate);

internal sealed record ProductionCostRollupOutputView(
    int LineNumber,
    Guid ItemId,
    string OutputType,
    QuantityView Quantity,
    string AllocationPercentage,
    MoneyView AllocatedCost,
    MoneyView UnitCost);

internal sealed record ProductionCostRollupView(
    Guid DefinitionId,
    Guid RevisionId,
    string RevisionCode,
    Guid LegalEntityId,
    DateOnly AsOf,
    QuantityView BatchQuantity,
    MoneyView TotalMaterialCost,
    MoneyView TotalLaborCost,
    MoneyView TotalMachineCost,
    MoneyView TotalOverheadCost,
    MoneyView TotalCost,
    bool HasMissingCosts,
    IReadOnlyList<ProductionCostRollupMaterialView> Materials,
    IReadOnlyList<ProductionCostRollupOperationView> Operations,
    IReadOnlyList<ProductionCostRollupOutputView> Outputs);
