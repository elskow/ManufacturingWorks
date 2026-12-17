using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record ProductionDefinition(Guid Id, int Version, string Code, string Name, Guid ItemId, Guid? LegalEntityId, Guid? FacilityId, string ProductionModel, string Status, Guid? ActiveRevisionId, IReadOnlyList<ProductionDefinitionRevision>? Revisions = null);

public sealed record ProductionDefinitionRevision(Guid Id, Guid DefinitionId, string RevisionCode, string Status, DateOnly EffectiveFrom, DateOnly? EffectiveTo, int Version, IReadOnlyList<ProductionDefinitionLine> Lines, IReadOnlyList<ProductionDefinitionOperation> Operations);

public sealed record ProductionDefinitionLine(Guid Id, int LineNumber, string LineType, Guid ItemId, QuantityValue Quantity, string Uom, string ScrapFactor, string IssuePolicy, string? PlannedYieldPercentage, string? OutputType);

public sealed record ProductionDefinitionOperation(Guid Id, int Sequence, Guid WorkCenterId, int SetupMinutes, string RunTimeMinutesPerUnit, string? Instructions);

public sealed record WorkCenter(Guid Id, Guid LegalEntityId, Guid FacilityId, string Code, string Name, string Status, IReadOnlyList<WorkCenterRate> Rates, int Version);

public sealed record WorkCenterRate(Guid Id, Guid WorkCenterId, MoneyValue LaborRatePerHour, MoneyValue MachineRatePerHour, string OverheadPercentage, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

public sealed record MaterialPlan(Guid Id, Guid LegalEntityId, string RunKey, DateOnly HorizonStart, DateOnly HorizonEnd, int BucketCount, string Status, int PlannedOrderCount, int PurchaseSuggestionCount, IReadOnlyList<string> WarningCodes, DateTimeOffset StartedAt, DateTimeOffset CompletedAt, IReadOnlyList<MaterialPlanLine> Lines);

public sealed record MaterialPlanLine(Guid Id, Guid ItemId, DateOnly BucketStart, DateOnly BucketEnd, QuantityValue DemandQuantity, QuantityValue SupplyQuantity, QuantityValue NetRequirement, string Action, Guid? ProductionOrderId, string? SourceReference, DateOnly NeedDate);

public sealed record ProductionOrder(Guid Id, int Version, string OrderNumber, Guid LegalEntityId, Guid FacilityId, Guid OutputItemId, QuantityValue PlannedQuantity, string ProductionModel, Guid DefinitionId, Guid DefinitionRevisionId, string RevisionCode, string Status, DateOnly PlannedStart, DateOnly PlannedFinish, QuantityValue OutputQuantity, QuantityValue ScrapQuantity, QuantityValue LossQuantity, string? Yield, Guid? ParentProductionOrderId, Guid? ParentLotId, Guid? OutputLotId, Guid? MaterialPlanId, string? CancellationReason, ProductionCostFacts? CostFacts, MoneyValue? VarianceValue, string? PostingReference, DateTimeOffset? ReleasedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ClosedAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<ProductionRequirement> MaterialRequirements, IReadOnlyList<ProductionOperation> Operations);

public sealed record ProductionRequirement(Guid Id, int LineNumber, Guid ItemId, QuantityValue RequiredQuantity, QuantityValue IssuedQuantity, QuantityValue ConsumedQuantity, QuantityValue OverConsumedQuantity, string ScrapFactor, string IssuePolicy);

public sealed record ProductionOperation(Guid Id, int Sequence, Guid WorkCenterId, int SetupMinutes, string RunTimeMinutesPerUnit, QuantityValue PlannedQuantity, QuantityValue StartedQuantity, QuantityValue CompletedQuantity, QuantityValue RejectedQuantity, string Status);

public sealed record ProductionCostFacts(MoneyValue MaterialValue, MoneyValue LaborValue, MoneyValue MachineValue, MoneyValue OverheadValue, MoneyValue WipValue);

public sealed record ProductionReport(Guid Id, Guid ProductionOrderId, string ReportType, string? ReportNumber, int? OperationSequence, Guid? WorkCenterId, QuantityValue? StartedQuantity, QuantityValue? CompletedQuantity, QuantityValue? RejectedQuantity, Guid ReportedBy, DateTimeOffset ReportedAt, DateTimeOffset CreatedAt);

