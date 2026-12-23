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
    Guid? ExistingInspectionId = null,
    Guid? PlanRevisionId = null);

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

public sealed record QualityDispositionReference(
    Guid LegalEntityId,
    Guid? InspectionId,
    Guid? NonconformanceId,
    Guid ItemId,
    Guid? LotId,
    decimal RequestedQuantity,
    string? TargetStatus,
    string? CurrentStatus);

public interface IQualityReferenceReader
{
    Task<bool> VerifyDisposition(
        QualityDispositionReference reference,
        CancellationToken cancellationToken);
}

public sealed record ManufacturingQualityGateQuery(
    Guid TenantId,
    Guid LegalEntityId,
    Guid ItemId,
    Guid SourceDocumentId,
    IReadOnlyCollection<Guid> LotIds);

public sealed record ManufacturingQualityGateResult(
    IReadOnlyList<Guid> OpenInspectionIds,
    IReadOnlyList<Guid> OpenNonconformanceIds);

public interface IManufacturingQualityGate
{
    Task<ManufacturingQualityGateResult> FindOpenAsync(
        ManufacturingQualityGateQuery query,
        CancellationToken cancellationToken);
}
