using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Platform;

public sealed record Tenant
{
    public Guid Id { get; init; }
    public int Version { get; init; }
    public string LegalName { get; init; } = "";
    public string CountryCode { get; init; } = "";
    public string TimeZone { get; init; } = "";
    public string BaseCurrency { get; init; } = "";
    public string Status { get; init; } = PlatformStatuses.Active;
    public DateTimeOffset ProvisionedAt { get; init; }
    public string ProvisioningRequestKey { get; init; } = "";
}

public sealed record Organization
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string Status { get; init; } = PlatformStatuses.Active;
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record LegalEntity
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid OrganizationId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string CountryCode { get; init; } = "";
    public string BaseCurrency { get; init; } = "";
    public string TimeZone { get; init; } = "";
    public string? TaxRegistrationNumber { get; init; }
    public bool IsVatRegistered { get; init; }
    public string? TaxOfficeCode { get; init; }
    public string? RegisteredAddress { get; init; }
    public string Status { get; init; } = PlatformStatuses.Active;
    public bool LegalHold { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeactivatedAt { get; init; }
}

public sealed record Facility
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string AddressLine1 { get; init; } = "";
    public string? AddressLine2 { get; init; }
    public string City { get; init; } = "";
    public string? PostalCode { get; init; }
    public string CountryCode { get; init; } = "";
    public string Status { get; init; } = PlatformStatuses.Active;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeactivatedAt { get; init; }
}

public sealed record Warehouse
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid? FacilityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string Status { get; init; } = PlatformStatuses.Active;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeactivatedAt { get; init; }
}

public sealed record StorageLocation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid WarehouseId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Zone { get; init; }
    public decimal? CapacityQuantity { get; init; }
    public int PutawayPriority { get; init; }
    public int PickPriority { get; init; }
    public bool IsDefault { get; init; }
    public string Status { get; init; } = PlatformStatuses.Active;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeactivatedAt { get; init; }
}

public sealed record Department
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid? FacilityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? CostCenterCode { get; init; }
    public string Status { get; init; } = PlatformStatuses.Active;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeactivatedAt { get; init; }
}

public sealed record DocumentSeries
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public string Module { get; init; } = "";
    public string DocumentType { get; init; } = "";
    public string Prefix { get; init; } = "";
    public int Year { get; init; }
    public int NextNumber { get; init; } = 1;
    public bool Financial { get; init; }
}

public sealed record AuditRecord
{
    public Guid Id { get; init; }
    public Guid? TenantId { get; init; }
    public Guid? LegalEntityId { get; init; }
    public Guid? ActorUserId { get; init; }
    public string? Actor { get; init; }
    public string ScopeType { get; init; } = "";
    public Guid? ScopeId { get; init; }
    public string Action { get; init; } = "";
    public string EntityType { get; init; } = "";
    public Guid EntityId { get; init; }
    public string? BeforeJson { get; init; }
    public string? AfterJson { get; init; }
    public string CorrelationId { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
}

public sealed record ExternalIdentity
{
    public Guid Id { get; init; }
    public string Provider { get; init; } = "";
    public string Subject { get; init; } = "";
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record OidcLoginCode
{
    public Guid Id { get; init; }
    public string CodeHash { get; init; } = "";
    public Guid UserId { get; init; }
    public Guid? TenantId { get; init; }
    public bool TenantSelectionRequired { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? ConsumedAt { get; init; }
}

public sealed record AppUser
{
    public Guid Id { get; init; }
    public string Email { get; init; } = "";
    public string PasswordHash { get; init; } = "";
    public bool IsActive { get; init; }
    public int FailedAttempts { get; init; }
    public DateTimeOffset? LockedUntil { get; init; }
    public DateTimeOffset? LastFailedAttemptAt { get; init; }
    public string? TotpSecret { get; init; }
    public bool TotpConfirmed { get; init; }
    public long? LastTotpStep { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record Membership
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid UserId { get; init; }
    public string Status { get; init; } = PlatformStatuses.Active;
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record RoleAssignment
{
    public Guid Id { get; init; }
    public Guid? MembershipId { get; init; }
    public Guid? UserId { get; init; }
    public string RoleCode { get; init; } = "";
    public string ScopeType { get; init; } = "";
    public Guid? ScopeId { get; init; }
    public DateTimeOffset EffectiveFrom { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record Invitation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Email { get; init; } = "";
    public string TokenHash { get; init; } = "";
    public Guid InvitedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? ConsumedAt { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
}

public sealed record PasswordResetToken
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public string TokenHash { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? ConsumedAt { get; init; }
    public string? RequestedByIp { get; init; }
}

public sealed record UserSession
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public Guid? TenantId { get; init; }
    public Guid? MembershipId { get; init; }
    public string Scope { get; init; } = "";
    public string RefreshTokenHash { get; init; } = "";
    public DateTimeOffset IssuedAt { get; init; }
    public DateTimeOffset AccessIssuedAt { get; init; }
    public DateTimeOffset AccessExpiresAt { get; init; }
    public DateTimeOffset RefreshExpiresAt { get; init; }
    public DateTimeOffset IdleExpiresAt { get; init; }
    public DateTimeOffset LastActivityAt { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
}

public sealed record ServiceAccount
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string Status { get; init; } = ServiceAccountStatuses.Active;
    public string[] Permissions { get; init; } = [];
    public bool AllLegalEntities { get; init; }
    public Guid[] LegalEntityIds { get; init; } = [];
    public string[] AllowedIpRanges { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record ApiKey
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ServiceAccountId { get; init; }
    public string Name { get; init; } = "";
    public string KeyPrefix { get; init; } = "";
    public string KeyHash { get; init; } = "";
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
    public DateTimeOffset? LastUsedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record IntegrationRequestLog
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ApiKeyId { get; init; }
    public Guid ServiceAccountId { get; init; }
    public string Method { get; init; } = "";
    public string Path { get; init; } = "";
    public int StatusCode { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
}

internal static class ServiceAccountStatuses
{
    internal const string Active = "active";
    internal const string Revoked = "revoked";
}

public sealed record Attachment
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string EntityType { get; init; } = "";
    public Guid EntityId { get; init; }
    public string FileName { get; init; } = "";
    public string ContentType { get; init; } = "";
    public long SizeBytes { get; init; }
    public string Checksum { get; init; } = "";
    public string StorageKey { get; init; } = "";
    public Guid? UploadedByUserId { get; init; }
    public DateTimeOffset UploadedAt { get; init; }
}

public sealed record TenantSettings
{
    public const int DefaultAuditRetentionYears = 10;
    public const int MinimumAuditRetentionYears = 1;
    public const int MaximumAuditRetentionYears = 30;

    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string MfaPolicy { get; init; } = "optional";
    public string DefaultTimeZone { get; init; } = "";
    public int AccessTokenMinutes { get; init; } = 15;
    public int RefreshTokenHours { get; init; } = 8;
    public int IdleTimeoutMinutes { get; init; } = 30;
    public string[] AttachmentMimeAllowlist { get; init; } = [];
    public int AuditRetentionYears { get; init; } = DefaultAuditRetentionYears;
}

public sealed record ApprovalConfiguration
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string DocumentType { get; init; } = "";
    public decimal Threshold { get; init; }
    public string ApproverRoleCode { get; init; } = "";
    public DateOnly EffectiveFrom { get; init; }
    public bool SegregationRequired { get; init; }
    public bool IsActive { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record OutboxMessage : IOutboxMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public string CorrelationId { get; set; } = "";
}

public sealed record ApprovalBand
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string DocumentType { get; init; } = "";
    public decimal MinAmount { get; init; }
    public DateOnly EffectiveFrom { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record ApprovalBandStep
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid BandId { get; init; }
    public int StepOrder { get; init; }
    public string ApproverRoleCode { get; init; } = "";
}

public sealed record ApprovalStep
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid InstanceId { get; init; }
    public int StepOrder { get; init; }
    public string ApproverRoleCode { get; init; } = "";
    public string Status { get; init; } = "";
    public Guid? DecidedByUserId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record ImportJob
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Kind { get; init; } = "";
    public string Status { get; init; } = "";
    public string FileName { get; init; } = "";
    public Guid? LegalEntityId { get; init; }
    public string Payload { get; init; } = "";
    public int RowCount { get; init; }
    public int ValidRowCount { get; init; }
    public int ErrorRowCount { get; init; }
    public int ImportedCount { get; init; }
    public string IssuesJson { get; init; } = "[]";
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset? CommittedAt { get; init; }
    public string? CommitIdempotencyKey { get; init; }
}

public sealed record ApprovalInstance
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string DocumentType { get; init; } = "";
    public Guid DocumentId { get; init; }
    public decimal Amount { get; init; }
    public string Currency { get; init; } = "";
    public int InstanceNumber { get; init; }
    public string Status { get; init; } = "";
    public int CurrentStepOrder { get; init; } = 1;
    public int TotalSteps { get; init; } = 1;
    public Guid RequestedByUserId { get; init; }
    public Guid? DecidedByUserId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public int Version { get; init; }
}
