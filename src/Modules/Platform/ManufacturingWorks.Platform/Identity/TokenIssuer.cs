using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.SharedKernel;
using Microsoft.IdentityModel.Tokens;

namespace ManufacturingWorks.Platform.Identity;

public sealed record IssuedAccessToken(string Token, DateTimeOffset ExpiresAt);

public sealed class TokenIssuer
{
    private readonly AuthOptions _options;
    private readonly JwtSecurityTokenHandler _handler = new();
    private readonly SigningCredentials _signingCredentials;

    public TokenIssuer(AuthOptions options)
    {
        _options = options;
        _signingCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey)),
            SecurityAlgorithms.HmacSha256);
    }

    public IssuedAccessToken IssueAccessToken(
        Guid sessionId,
        Guid userId,
        Guid? tenantId,
        Guid? membershipId,
        string scope,
        IEnumerable<string> permissions,
        DateTimeOffset issuedAt,
        TimeSpan? accessLifetime = null)
    {
        var expiresAt = issuedAt + (accessLifetime ?? _options.AccessLifetime);
        var claims = new List<Claim>
        {
            new(SessionClaims.UserId, userId.ToString()),
            new(SessionClaims.Scope, scope),
            new(SessionClaims.SessionId, sessionId.ToString()),
        };

        if (tenantId is { } tenant)
        {
            claims.Add(new Claim(SessionClaims.TenantId, tenant.ToString()));
        }

        if (membershipId is { } membership)
        {
            claims.Add(new Claim(SessionClaims.MembershipId, membership.ToString()));
        }

        claims.AddRange(permissions
            .Distinct(StringComparer.Ordinal)
            .Select(permission => new Claim(SessionClaims.Permission, permission)));

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: issuedAt.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: _signingCredentials);

        return new IssuedAccessToken(_handler.WriteToken(token), expiresAt);
    }

    public static string CreateRefreshToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));

    public static string HashRefreshToken(string refreshToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));

    public static string CreateOpaqueToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    public static string HashOpaqueToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static bool OpaqueTokenMatches(string token, string tokenHash) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(HashOpaqueToken(token)),
            Encoding.ASCII.GetBytes(tokenHash));
}
