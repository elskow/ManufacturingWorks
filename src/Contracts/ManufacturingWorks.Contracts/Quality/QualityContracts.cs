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

public sealed record OpenInspectionRequest(
    Guid LegalEntityId,
    Guid ItemId,
    InspectionSourceType SourceType,
    string SourceEventId,
    Guid? SourceDocumentId,
    Guid? LotId,
    decimal? Quantity,
    string? Uom,
    Guid? InspectionPlanId = null);

public interface IInspectionGate
{
    Task<InspectionRequirement> RequiresInspection(
        Guid itemId,
        InspectionSourceType sourceType,
        Guid legalEntityId,
        CancellationToken cancellationToken);

    Task<Guid?> OpenInspection(
        OpenInspectionRequest request,
        CancellationToken cancellationToken);
}
