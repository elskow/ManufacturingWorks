using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record Tenant(Guid Id, int Version, string LegalName, string CountryCode, string TimeZone, string BaseCurrency, string Status, DateTimeOffset ProvisionedAt);

public sealed record ProvisionedTenant(Guid TenantId, Guid OrganizationId, Guid LegalEntityId, Guid FacilityId, Guid WarehouseId, Guid StorageLocationId);

public sealed record TenantSettingsView(
    Guid TenantId,
    int Version,
    string MfaPolicy,
    string DefaultTimeZone,
    int AccessTokenMinutes,
    int RefreshTokenHours,
    int IdleTimeoutMinutes,
    string[] AttachmentMimeAllowlist,
    int AuditRetentionYears);

public sealed record TotpEnrollment(string Secret, string OtpauthUri);

public sealed record TotpConfirmation(bool Confirmed);

public sealed record Attachment(
    Guid Id,
    Guid TenantId,
    string EntityType,
    Guid EntityId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Checksum,
    Guid? UploadedByUserId,
    DateTimeOffset UploadedAt);

public sealed record Organization(Guid Id, int Version, string Code, string Name, string Status);

public sealed record LegalEntity(
    Guid Id,
    int Version,
    Guid OrganizationId,
    string Code,
    string Name,
    string CountryCode,
    string TimeZone,
    string BaseCurrency,
    string Status,
    string? TaxRegistrationNumber,
    bool IsVatRegistered,
    string? TaxOfficeCode,
    string? RegisteredAddress);

public sealed record Address(string Line1, string? Line2, string City, string? PostalCode, string CountryCode);

public sealed record Facility(Guid Id, int Version, Guid LegalEntityId, string Code, string Name, Address? Address, string Status);

public sealed record Warehouse(Guid Id, int Version, Guid LegalEntityId, Guid? FacilityId, string Code, string Name, Guid? DefaultStorageLocationId, string Status);

public sealed record StorageLocation(Guid Id, int Version, Guid WarehouseId, string Code, string Name, bool IsDefault, string Status, string? Zone, decimal? CapacityQuantity, int PutawayPriority, int PickPriority);

public sealed record DocumentRef(string Module, string DocumentType, Guid DocumentId, string? DocumentNumber, int? Version);

public sealed record ApprovalBandStep(int StepOrder, string ApproverRoleCode);

public sealed record ApprovalBand(
    Guid Id,
    Guid LegalEntityId,
    string DocumentType,
    decimal MinAmount,
    DateOnly EffectiveFrom,
    IReadOnlyList<ApprovalBandStep> Steps,
    DateTimeOffset CreatedAt,
    int Version);

public sealed record ApprovalStepSnapshot(
    int StepOrder,
    string ApproverRoleCode,
    string Status,
    Guid? DecidedByUserId,
    string? Reason,
    DateTimeOffset? DecidedAt);

public sealed record ApprovalInstance(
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
    int CurrentStepOrder,
    int TotalSteps,
    IReadOnlyList<ApprovalStepSnapshot>? Steps,
    int Version);

public sealed record ApprovalConfiguration(
    Guid Id,
    Guid LegalEntityId,
    string DocumentType,
    decimal Threshold,
    string ApproverRoleCode,
    DateOnly EffectiveFrom,
    bool SegregationRequired,
    bool IsActive,
    DateTimeOffset CreatedAt,
    int Version);

public sealed record DocumentSeries(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    string Module,
    string DocumentType,
    string Prefix,
    int Year,
    int NextNumber,
    bool Financial);

public sealed record AuditRecord(
    Guid Id,
    Guid? TenantId,
    Guid? LegalEntityId,
    Guid? ActorUserId,
    string ScopeType,
    Guid? ScopeId,
    string EntityType,
    Guid EntityId,
    string Action,
    System.Text.Json.JsonElement? Before,
    System.Text.Json.JsonElement? After,
    string CorrelationId,
    DateTimeOffset OccurredAt,
    string? ActorEmail = null,
    string? LegalEntityCode = null,
    string? LegalEntityName = null,
    string? Actor = null);

public sealed record Membership(Guid Id, Guid UserId, string Email, string Status, IReadOnlyList<string> Roles, bool UserActive, DateTimeOffset CreatedAt, int FailedAttempts, DateTimeOffset? LockedUntil);

public sealed record UserSessionView(
    Guid Id,
    Guid UserId,
    Guid? TenantId,
    string Scope,
    DateTimeOffset IssuedAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset AccessExpiresAt,
    DateTimeOffset RefreshExpiresAt,
    DateTimeOffset? RevokedAt);

public sealed record TotpStatus(bool Enrolled, bool Confirmed);

public sealed record RoleAssignment(Guid Id, Guid MembershipId, Guid UserId, string RoleCode, string ScopeType, Guid? ScopeId, DateTimeOffset EffectiveFrom, DateTimeOffset CreatedAt);

public sealed record AuthorizationDecision(bool Permitted, string? DecidingScopeType, Guid? DecidingScopeId, string? ReasonCode);

public sealed record Invitation(
    Guid Id,
    string Email,
    string ScopeType,
    Guid ScopeId,
    string? Token,
    string Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RevokedAt,
    Guid InvitedByUserId,
    bool EmailSent);

public sealed record OidcExchangeResponse(SessionResponse Session, string Email);

public sealed record InvitationCreated(
    Guid Id,
    string Email,
    string ScopeType,
    Guid ScopeId,
    string Token,
    string Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RevokedAt,
    bool EmailSent,
    Guid InvitedByUserId);

public sealed record RoleCatalog(string CatalogVersion, IReadOnlyList<Role> Items);

public sealed record Role(string Code, string Name, IReadOnlyList<string> Permissions);

public sealed record WebhookSubscription(
    Guid Id,
    int Version,
    string Name,
    string Url,
    string[] EventTypes,
    bool Active,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailureAt,
    int PendingDeliveries,
    int FailedDeliveries);

public sealed record WebhookSubscriptionCreated(WebhookSubscription Subscription, string Secret);

public sealed record WebhookSecret(string Secret);

public sealed record WebhookTestResult(Guid DeliveryId, bool Success, int? ResponseStatus, string? Error);

public sealed record WebhookEventGroup(string Module, IReadOnlyList<string> Types);

public sealed record WebhookDelivery(
    Guid Id,
    Guid SubscriptionId,
    string Module,
    Guid EventId,
    string EventType,
    string Status,
    int Attempts,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? LastAttemptAt,
    int? ResponseStatus,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);
