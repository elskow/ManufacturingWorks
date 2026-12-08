namespace ManufacturingWorks.Contracts.Platform;

public enum ScopeType
{
    Tenant,
    Organization,
    LegalEntity,
    Facility,
    Warehouse,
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
}

public sealed record DocumentNumberRequest(string Module, string DocumentType, Guid LegalEntityId);

public sealed record DocumentNumber(string Value, int Sequence);

public interface IDocumentNumbering
{
    Task<DocumentNumber> Allocate(DocumentNumberRequest request, CancellationToken cancellationToken);
}

public sealed record LegalEntitySnapshot(
    Guid LegalEntityId,
    string CountryCode,
    string BaseCurrency,
    string TimeZone,
    bool IsActive);

public interface ILegalEntityDirectory
{
    Task<LegalEntitySnapshot> Get(Guid legalEntityId, CancellationToken cancellationToken);
}

public sealed record AuditEntry(
    string Action,
    string EntityType,
    Guid EntityId,
    Guid LegalEntityId,
    object? Before,
    object? After);

public interface IAuditTrail
{
    Task Append(AuditEntry entry, CancellationToken cancellationToken);
}
