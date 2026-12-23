namespace ManufacturingWorks.Platform.Identity;

public sealed record SessionTokensResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);

public sealed record SessionResponse(
    Guid Id,
    Guid UserId,
    string Scope,
    Guid? TenantId,
    Guid? MembershipId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset? RevokedAt,
    SessionTokensResponse Tokens);

public sealed record CurrentSessionResponse(
    Guid Id,
    Guid UserId,
    string Scope,
    Guid? TenantId,
    Guid? MembershipId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset? RevokedAt);

public sealed record SessionView(
    Guid Id,
    Guid UserId,
    Guid? TenantId,
    string Scope,
    DateTimeOffset IssuedAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset AccessExpiresAt,
    DateTimeOffset RefreshExpiresAt,
    DateTimeOffset? RevokedAt);
