namespace ManufacturingWorks.Contracts.Quality;

public enum InspectionSourceType
{
    GoodsReceipt,
    ProductionOutput,
    SalesReturn,
}

public sealed record InspectionRequirement(
    bool Required,
    Guid? InspectionPlanId = null,
    Guid? ExistingInspectionId = null);

public interface IInspectionGate
{
    Task<InspectionRequirement> RequiresInspection(
        Guid itemId,
        InspectionSourceType sourceType,
        Guid legalEntityId,
        CancellationToken cancellationToken);
}
