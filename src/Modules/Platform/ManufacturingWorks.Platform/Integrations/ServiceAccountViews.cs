namespace ManufacturingWorks.Platform.Integrations;

public sealed record ServiceAccountView(
    Guid Id,
    string Name,
    string? Description,
    string Status,
    string[] Permissions,
    bool AllLegalEntities,
    Guid[] LegalEntityIds,
    string[] AllowedIpRanges,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version)
{
    internal static ServiceAccountView From(ServiceAccount account) => new(
        account.Id,
        account.Name,
        account.Description,
        account.Status,
        account.Permissions,
        account.AllLegalEntities,
        account.LegalEntityIds,
        account.AllowedIpRanges,
        account.CreatedAt,
        account.UpdatedAt,
        account.Version);
}

public sealed record ApiKeyView(
    Guid Id,
    Guid ServiceAccountId,
    string Name,
    string KeyPrefix,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset CreatedAt,
    int Version)
{
    internal static ApiKeyView From(ApiKey key) => new(
        key.Id,
        key.ServiceAccountId,
        key.Name,
        key.KeyPrefix,
        key.ExpiresAt,
        key.RevokedAt,
        key.LastUsedAt,
        key.CreatedAt,
        key.Version);
}

public sealed record ApiKeyCreatedView(ApiKeyView Key, string Secret, string Token);

public sealed record ApiKeyRotatedView(ApiKeyView Key, string Secret, string Token, Guid ReplacedKeyId);
