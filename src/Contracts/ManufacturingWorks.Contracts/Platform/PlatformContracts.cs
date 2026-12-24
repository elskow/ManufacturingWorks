using System.Data.Common;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Contracts.Platform;

public enum ScopeType
{
    Tenant,
    Organization,
    LegalEntity,
    Facility,
    Warehouse,
    StorageLocation,
}

public sealed record OpenScopeDocument(
    string Module,
    string DocumentType,
    Guid DocumentId,
    string DocumentNumber,
    string Status);

public interface IOpenScopeTransactionReader
{
    Task<IReadOnlyList<OpenScopeDocument>> FindOpenAsync(
        Guid tenantId,
        ScopeType scopeType,
        Guid scopeId,
        CancellationToken cancellationToken);
}

public sealed record PermissionRequest(string Permission, ScopeType ScopeType, Guid ScopeId);

public sealed record PermissionDecision(
    bool Permitted,
    ScopeType? DecidingScopeType = null,
    Guid? DecidingScopeId = null,
    string? ReasonCode = null);

public interface IPermissionEvaluator
{
    Task<PermissionDecision> Evaluate(PermissionRequest request, CancellationToken cancellationToken);

    Task<PermissionDecision> EvaluateForUser(
        PermissionRequest request,
        Guid userId,
        Guid membershipId,
        Guid tenantId,
        CancellationToken cancellationToken);

    Task<PermissionDecision> EvaluateCovering(
        string permission,
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken);
}

public interface IScopeAuthorizer
{
    Task DemandScope(string permission, ScopeType scopeType, Guid scopeId, CancellationToken cancellationToken);

    Task Demand(string permission, Guid legalEntityId, CancellationToken cancellationToken);

    Task DemandFacility(string permission, Guid facilityId, CancellationToken cancellationToken);

    Task DemandWarehouse(string permission, Guid warehouseId, CancellationToken cancellationToken);

    Task<bool> Allows(string permission, Guid legalEntityId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> AllowedLegalEntityIds(
        string permission,
        IReadOnlyCollection<Guid> candidateIds,
        CancellationToken cancellationToken);
}

public sealed record ApprovalQuery(
    Guid LegalEntityId,
    string DocumentType,
    decimal Amount,
    DateOnly Date);

public sealed record ApprovalDecision(
    bool RequiresApproval,
    Guid? ConfigurationId,
    string? ApproverRoleCode,
    decimal Threshold,
    int StepsTotal = 1,
    IReadOnlyList<string>? ApproverRoleCodes = null);

public sealed record ApprovalStepSnapshot(
    int StepOrder,
    string ApproverRoleCode,
    string Status,
    Guid? DecidedByUserId,
    string? Reason,
    DateTimeOffset? DecidedAt);

public sealed record ApprovalInstanceSnapshot(
    Guid InstanceId,
    Guid TenantId,
    Guid LegalEntityId,
    string DocumentType,
    Guid DocumentId,
    decimal Amount,
    string Currency,
    int InstanceNumber,
    string Status,
    Guid RequestedByUserId,
    Guid? DecidedByUserId,
    string? Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt,
    int CurrentStepOrder = 1,
    int TotalSteps = 1,
    IReadOnlyList<ApprovalStepSnapshot>? Steps = null,
    int Version = 1);

public sealed record ApprovalInstanceFilter(
    string? Status = null,
    string? DocumentType = null,
    Guid? LegalEntityId = null,
    Guid? DocumentId = null,
    DateTimeOffset? BeforeCreatedAt = null,
    Guid? BeforeId = null,
    int Limit = 50);

public sealed record ApprovalInstancePage(
    IReadOnlyList<ApprovalInstanceSnapshot> Items,
    bool HasMore);

public interface IApprovalWorkflow
{
    Task<ApprovalDecision> Decide(ApprovalQuery query, CancellationToken cancellationToken);

    Task<ApprovalInstanceSnapshot?> Open(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<ApprovalInstanceSnapshot> OpenRequired(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<ApprovalInstanceSnapshot> Approve(
        Guid instanceId,
        string? reason,
        CancellationToken cancellationToken,
        int? expectedVersion = null);

    Task<ApprovalInstanceSnapshot> Reject(
        Guid instanceId,
        string reason,
        CancellationToken cancellationToken,
        int? expectedVersion = null);

    Task<ApprovalInstanceSnapshot> Get(Guid instanceId, CancellationToken cancellationToken);

    Task<ApprovalInstanceSnapshot?> GetVisible(Guid instanceId, CancellationToken cancellationToken);

    Task<ApprovalInstancePage> List(ApprovalInstanceFilter filter, CancellationToken cancellationToken);

    Task<bool> RequiresSegregation(
        Guid legalEntityId,
        string documentType,
        DateOnly date,
        CancellationToken cancellationToken);
}

public sealed record AttachmentEntityScope(string ScopeType, Guid ScopeId, bool CanDelete = false);

public sealed record AttachmentSnapshot(Guid Id, Guid TenantId, string EntityType, Guid EntityId);

public interface IAttachmentDirectory
{
    Task<AttachmentSnapshot?> Get(Guid tenantId, Guid attachmentId, CancellationToken cancellationToken);
}

public interface IAttachmentEntityValidator
{
    bool Supports(string entityType);

    Task<AttachmentEntityScope?> ResolveAsync(
        Guid tenantId,
        string entityType,
        Guid entityId,
        CancellationToken cancellationToken);
}

public sealed record DocumentNumberRequest(string Module, string DocumentType, Guid LegalEntityId, Guid? TenantId = null);

public sealed record DocumentNumber(string Value, int Sequence);

public interface IDocumentNumbering
{
    Task<DocumentNumber> Allocate(DocumentNumberRequest request, CancellationToken cancellationToken);

    Task<DocumentNumber> AllocateWithinTransaction(
        DocumentNumberRequest request,
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken);
}

public sealed record DepartmentSnapshot(
    Guid Id,
    string Code,
    string Name,
    bool IsActive,
    Guid LegalEntityId,
    Guid? FacilityId);

public interface IDepartmentDirectory
{
    Task<DepartmentSnapshot?> GetAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken);

    Task<bool> EnsureActiveAsync(
        Guid tenantId,
        Guid departmentId,
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken);
}

public sealed record LegalEntitySnapshot(
    Guid LegalEntityId,
    string CountryCode,
    string BaseCurrency,
    string TimeZone,
    bool IsActive,
    string? TaxRegistrationNumber = null,
    bool IsVatRegistered = false,
    string? TaxOfficeCode = null,
    string? RegisteredAddress = null,
    string? LegalEntityName = null);

public interface ILegalEntityDirectory
{
    Task<LegalEntitySnapshot> Get(Guid legalEntityId, CancellationToken cancellationToken);

    Task<LegalEntitySnapshot> GetForTenant(Guid tenantId, Guid legalEntityId, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, LegalEntitySnapshot>> GetMany(
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken);
}

public sealed record FacilitySnapshot(
    Guid FacilityId,
    Guid LegalEntityId,
    string Code,
    bool IsActive);

public interface IFacilityDirectory
{
    Task<FacilitySnapshot?> Find(Guid facilityId, CancellationToken cancellationToken);

    Task<FacilitySnapshot?> FindActiveAsync(Guid legalEntityId, CancellationToken cancellationToken);
}

public sealed record AuditEntry(
    string Action,
    string EntityType,
    Guid EntityId,
    Guid LegalEntityId,
    object? Before,
    object? After,
    Guid? TenantId = null,
    Guid? ActorUserId = null,
    string? Actor = null);

public interface IAuditTrail
{
    Task Append(AuditEntry entry, CancellationToken cancellationToken);

    Task AppendMany(IReadOnlyList<AuditEntry> entries, CancellationToken cancellationToken);
}

public interface IPostedJournalReader
{
    Task<bool> HasPostedJournal(Guid tenantId, Guid legalEntityId, CancellationToken cancellationToken);
}

public interface IUserDirectory
{
    Task<IReadOnlyDictionary<Guid, string>> GetEmails(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}

public interface IMembershipDirectory
{
    Task<Guid?> FindActiveMembershipIdAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
}

public sealed record WarehouseSnapshot(
    Guid WarehouseId,
    Guid TenantId,
    Guid LegalEntityId,
    Guid? DefaultStorageLocationId,
    bool IsActive);

public sealed record StorageLocationSnapshot(
    Guid StorageLocationId,
    Guid WarehouseId,
    bool IsDefault,
    bool IsActive,
    string? Zone = null,
    decimal? CapacityQuantity = null,
    int PutawayPriority = 0,
    int PickPriority = 0,
    string Code = "",
    string Name = "");

public sealed record WarehouseLocationSnapshot(
    Guid WarehouseId,
    Guid TenantId,
    Guid LegalEntityId,
    bool IsWarehouseActive,
    Guid? DefaultStorageLocationId,
    StorageLocationSnapshot? RequestedLocation);

public interface IWarehouseDirectory
{
    Task<WarehouseSnapshot?> Find(Guid warehouseId, CancellationToken cancellationToken);

    Task<WarehouseSnapshot?> FindByCode(
        Guid tenantId,
        Guid legalEntityId,
        string code,
        CancellationToken cancellationToken);

    Task<StorageLocationSnapshot?> FindLocation(Guid storageLocationId, CancellationToken cancellationToken);

    Task<StorageLocationSnapshot?> FindLocationByCode(
        Guid tenantId,
        Guid warehouseId,
        string code,
        CancellationToken cancellationToken);

    Task<WarehouseLocationSnapshot?> Resolve(
        Guid warehouseId,
        Guid? storageLocationId,
        CancellationToken cancellationToken);

    Task<WarehouseLocationSnapshot?> FindDefault(
        Guid legalEntityId,
        Guid? facilityId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<StorageLocationSnapshot>> ListLocationsAsync(
        Guid warehouseId,
        CancellationToken cancellationToken);
}

public sealed record InboundIntegrationRequest(
    Guid TenantId,
    string Source,
    string? ExternalId,
    string? IdempotencyKey,
    string Payload);

public sealed record InboundIntegrationReceipt(
    Guid Id,
    Guid TenantId,
    string Source,
    string? ExternalId,
    string? IdempotencyKey,
    string Payload,
    string PayloadHash,
    string Status,
    string? ResponseJson,
    string? Error,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? ProcessedAt,
    int Version,
    bool Duplicate);

public interface IInboundIntegrationInbox
{
    Task<InboundIntegrationReceipt> ReceiveAsync(
        InboundIntegrationRequest request,
        CancellationToken cancellationToken);

    Task<InboundIntegrationReceipt> MarkProcessedAsync(
        Guid tenantId,
        Guid messageId,
        string? responseJson,
        CancellationToken cancellationToken);

    Task<InboundIntegrationReceipt> MarkFailedAsync(
        Guid tenantId,
        Guid messageId,
        string error,
        CancellationToken cancellationToken);

    Task<InboundIntegrationReceipt?> FindAsync(
        Guid tenantId,
        Guid messageId,
        CancellationToken cancellationToken);
}

public sealed record ExternalReferenceSnapshot(
    Guid Id,
    Guid TenantId,
    string Module,
    string EntityType,
    Guid EntityId,
    string ExternalSystem,
    string ExternalId,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public interface IExternalReferenceRegistry
{
    Task<ExternalReferenceSnapshot> UpsertAsync(
        Guid tenantId,
        string module,
        string entityType,
        Guid entityId,
        string externalSystem,
        string externalId,
        CancellationToken cancellationToken);

    Task<ExternalReferenceSnapshot?> FindAsync(
        Guid tenantId,
        string module,
        string entityType,
        string externalSystem,
        string externalId,
        CancellationToken cancellationToken);
}

public interface ITenantExportSink : ITenantJsonExportSink
{
}

public interface ITenantExportContributor
{
    string Module { get; }

    Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken);
}
