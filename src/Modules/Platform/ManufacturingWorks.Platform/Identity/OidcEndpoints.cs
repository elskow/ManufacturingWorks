using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ManufacturingWorks.Platform.Identity;

public sealed class OidcOptions
{
    public string Authority { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string ClientSecret { get; init; } = "";
    public string RedirectUri { get; init; } = "";
    public string WebBaseUrl { get; init; } = "";

    public bool Enabled =>
        !string.IsNullOrWhiteSpace(Authority)
        && !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(RedirectUri)
        && !string.IsNullOrWhiteSpace(WebBaseUrl);
}

internal sealed record OidcDiscovery(
    string Issuer,
    string AuthorizationEndpoint,
    string TokenEndpoint,
    string JwksUri);

internal sealed class OidcClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly OidcOptions _options;
    private OidcDiscovery? _discovery;
    private DateTimeOffset _discoveryFetchedAt = DateTimeOffset.MinValue;

    public OidcClient(OidcOptions options)
    {
        _options = options;
    }

    internal async Task<OidcDiscovery> DiscoveryAsync(CancellationToken cancellationToken)
    {
        if (_discovery is not null && DateTimeOffset.UtcNow - _discoveryFetchedAt < TimeSpan.FromHours(1))
        {
            return _discovery;
        }

        var authority = _options.Authority.TrimEnd('/');
        using var response = await Http.GetAsync($"{authority}/.well-known/openid-configuration", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        _discovery = new OidcDiscovery(
            root.GetProperty("issuer").GetString() ?? authority,
            root.GetProperty("authorization_endpoint").GetString() ?? "",
            root.GetProperty("token_endpoint").GetString() ?? "",
            root.GetProperty("jwks_uri").GetString() ?? "");
        _discoveryFetchedAt = DateTimeOffset.UtcNow;
        return _discovery;
    }

    internal async Task<string> ExchangeCodeAsync(string code, CancellationToken cancellationToken)
    {
        var discovery = await DiscoveryAsync(cancellationToken);
        using var form = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("grant_type", "authorization_code"),
            new KeyValuePair<string, string>("code", code),
            new KeyValuePair<string, string>("redirect_uri", _options.RedirectUri),
            new KeyValuePair<string, string>("client_id", _options.ClientId),
            new KeyValuePair<string, string>("client_secret", _options.ClientSecret),
        ]);
        using var response = await Http.PostAsync(discovery.TokenEndpoint, form, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.GetProperty("id_token").GetString()
            ?? throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The identity provider returned no identity token.");
    }

    internal async Task<OidcIdentity> ValidateAsync(string idToken, string expectedNonce, CancellationToken cancellationToken)
    {
        var discovery = await DiscoveryAsync(cancellationToken);
        using var response = await Http.GetAsync(discovery.JwksUri, cancellationToken);
        response.EnsureSuccessStatusCode();
        var jwks = new JsonWebKeySet(await response.Content.ReadAsStringAsync(cancellationToken));
        var handler = new JsonWebTokenHandler();
        var validation = await handler.ValidateTokenAsync(
            idToken,
            new TokenValidationParameters
            {
                TryAllIssuerSigningKeys = true,
                IssuerSigningKeys = jwks.GetSigningKeys(),
                ValidIssuer = discovery.Issuer,
                ValidAudience = _options.ClientId,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromMinutes(2),
            });

        if (!validation.IsValid || validation.ClaimsIdentity is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The identity token is not valid.");
        }

        var claims = validation.ClaimsIdentity.Claims.ToDictionary(x => x.Type, x => x.Value);
        var subject = claims.GetValueOrDefault("sub") ?? "";
        var email = (claims.GetValueOrDefault("email") ?? "").Trim().ToLowerInvariant();
        var nonce = claims.GetValueOrDefault("nonce") ?? "";

        if (subject.Length == 0 || email.Length == 0 || !string.Equals(nonce, expectedNonce, StringComparison.Ordinal))
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The identity token does not match this sign-in attempt.");
        }

        if (claims.TryGetValue("email_verified", out var verified)
            && !string.Equals(verified, "true", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(verified, "True", StringComparison.Ordinal))
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The identity provider has not verified the email address.");
        }

        return new OidcIdentity(subject, email, (claims.GetValueOrDefault("name") ?? "").Trim());
    }
}

internal sealed record OidcIdentity(string Subject, string Email, string Name);

internal sealed record OidcExchangeRequest(string? Code);

internal sealed record OidcExchangeResponse(SessionResponse Session, string Email);

internal static class OidcEndpoints
{
    private const string StateCookie = "oidc_state";
    private const string NonceCookie = "oidc_nonce";
    private const string TenantCookie = "oidc_tenant";
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);

    internal static async Task<IResult> Login(
        HttpContext http,
        OidcOptions options,
        OidcClient client,
        Guid? tenantId,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Single sign-on is not configured on this deployment.");
        }

        var discovery = await client.DiscoveryAsync(cancellationToken);
        var state = RandomToken();
        var nonce = RandomToken();
        var secure = http.Request.IsHttps;

        http.Response.Cookies.Append(StateCookie, state, CookieOptions(secure));
        http.Response.Cookies.Append(NonceCookie, nonce, CookieOptions(secure));
        http.Response.Cookies.Append(TenantCookie, tenantId?.ToString() ?? "", CookieOptions(secure));

        var query = string.Join(
            "&",
            $"response_type=code",
            $"client_id={Uri.EscapeDataString(options.ClientId)}",
            $"redirect_uri={Uri.EscapeDataString(options.RedirectUri)}",
            $"scope={Uri.EscapeDataString("openid email profile")}",
            $"state={Uri.EscapeDataString(state)}",
            $"nonce={Uri.EscapeDataString(nonce)}");

        return Results.Redirect($"{discovery.AuthorizationEndpoint}?{query}");
    }

    internal static async Task<IResult> Callback(
        HttpContext http,
        PlatformDbContext database,
        PasswordHashing hashing,
        OidcOptions options,
        OidcClient client,
        string? code,
        string? state,
        string? error,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(error) == false)
        {
            return Results.Redirect($"{options.WebBaseUrl.TrimEnd('/')}/sign-in?error=OIDC_FAILED&detail=Single%20sign-on%20failed.");
        }

        var expectedState = http.Request.Cookies[StateCookie] ?? "";
        var expectedNonce = http.Request.Cookies[NonceCookie] ?? "";
        var tenantText = http.Request.Cookies[TenantCookie] ?? "";

        if (string.IsNullOrWhiteSpace(expectedState) || !string.Equals(state, expectedState, StringComparison.Ordinal))
        {
            return Results.Redirect($"{options.WebBaseUrl.TrimEnd('/')}/sign-in?error=OIDC_FAILED&detail=Single%20sign-on%20state%20mismatch.");
        }

        OidcIdentity identity;

        try
        {
            var idToken = await client.ExchangeCodeAsync(code, cancellationToken);
            identity = await client.ValidateAsync(idToken, expectedNonce, cancellationToken);
        }
        catch (Rejection)
        {
            return Results.Redirect($"{options.WebBaseUrl.TrimEnd('/')}/sign-in?error=OIDC_FAILED&detail=Single%20sign-on%20failed.");
        }

        var discovery = await client.DiscoveryAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var user = await ResolveUserAsync(database, hashing, discovery, identity, now, cancellationToken);

        Guid.TryParse(tenantText, out var requestedTenant);
        var memberships = await SessionIssuer.ActiveMemberships(database, user.Id, cancellationToken);
        Guid? tenantId = null;
        var selectionRequired = false;

        if (requestedTenant != Guid.Empty)
        {
            tenantId = requestedTenant;
        }
        else if (memberships.Count == 1)
        {
            tenantId = memberships[0].TenantId;
        }
        else if (memberships.Count > 1)
        {
            selectionRequired = true;
        }

        var bridgeCode = RandomToken();
        database.OidcLoginCodes.Add(new OidcLoginCode
        {
            Id = Guid.NewGuid(),
            CodeHash = TokenIssuer.HashRefreshToken(bridgeCode),
            UserId = user.Id,
            TenantId = tenantId,
            TenantSelectionRequired = selectionRequired,
            CreatedAt = now,
            ExpiresAt = now + CodeLifetime,
        });
        await database.SaveChangesAsync(cancellationToken);

        var secure = http.Request.IsHttps;
        http.Response.Cookies.Delete(StateCookie, CookieOptions(secure));
        http.Response.Cookies.Delete(NonceCookie, CookieOptions(secure));
        http.Response.Cookies.Delete(TenantCookie, CookieOptions(secure));

        return Results.Redirect($"{options.WebBaseUrl.TrimEnd('/')}/auth/oidc/complete?code={Uri.EscapeDataString(bridgeCode)}");
    }

    internal static async Task<IResult> Exchange(
        OidcExchangeRequest request,
        PlatformDbContext database,
        TokenIssuer tokenIssuer,
        AuthOptions options,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Code))
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "A sign-in code is required.");
        }

        var now = DateTimeOffset.UtcNow;
        var codeHash = TokenIssuer.HashRefreshToken(request.Code.Trim());
        var bridge = await database.OidcLoginCodes
            .FirstOrDefaultAsync(x => x.CodeHash == codeHash, cancellationToken);

        if (bridge is null || bridge.ConsumedAt is not null || bridge.ExpiresAt <= now)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The sign-in code is not valid or has expired.");
        }

        if (bridge.TenantSelectionRequired)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_MEMBERSHIP_SELECTION_REQUIRED,
                "The user holds memberships in more than one tenant; retry single sign-on with a tenant identifier.");
        }

        var user = await database.Users
            .FirstOrDefaultAsync(x => x.Id == bridge.UserId, cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The user account is not active.");
        }

        Membership? membership = null;

        if (bridge.TenantId is { } tenantId)
        {
            membership = (await SessionIssuer.ActiveMemberships(database, user.Id, cancellationToken))
                .FirstOrDefault(x => x.TenantId == tenantId)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The tenant has no active membership for this user.");
        }
        else
        {
            var memberships = await SessionIssuer.ActiveMemberships(database, user.Id, cancellationToken);

            if (memberships.Count > 1)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_MEMBERSHIP_SELECTION_REQUIRED,
                    "The user holds memberships in more than one tenant; retry single sign-on with a tenant identifier.");
            }

            membership = memberships.FirstOrDefault();
        }

        var platformRoleCodes = await SessionPermissions.PlatformRoleCodes(database, user.Id, cancellationToken);

        if (membership is null && platformRoleCodes.Count == 0)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The user account cannot sign in.");
        }

        var settings = membership is null
            ? null
            : await database.TenantSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == membership.TenantId, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var consumed = await database.OidcLoginCodes
            .Where(x => x.Id == bridge.Id && x.ConsumedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.ConsumedAt, now),
                cancellationToken);

        if (consumed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The sign-in code was already used.");
        }

        var response = await SessionIssuer.IssueAsync(
            database,
            tokenIssuer,
            options,
            user,
            membership,
            platformRoleCodes,
            settings,
            now,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(new OidcExchangeResponse(response, user.Email));
    }

    private static async Task<AppUser> ResolveUserAsync(
        PlatformDbContext database,
        PasswordHashing hashing,
        OidcDiscovery discovery,
        OidcIdentity identity,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var link = await database.ExternalIdentities
            .FirstOrDefaultAsync(
                x => x.Provider == discovery.Issuer && x.Subject == identity.Subject,
                cancellationToken);

        if (link is not null)
        {
            var linked = await database.Users
                .FirstOrDefaultAsync(x => x.Id == link.UserId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The linked user account does not exist.");

            if (!linked.IsActive)
            {
                throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The user account is not active.");
            }

            return linked;
        }

        var user = await database.Users
            .FirstOrDefaultAsync(x => x.Email.ToLower() == identity.Email, cancellationToken);

        if (user is null)
        {
            user = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = identity.Email,
                PasswordHash = hashing.Hash(Guid.NewGuid().ToString("N")),
                IsActive = true,
                CreatedAt = now,
            };
            database.Users.Add(user);
        }
        else if (!user.IsActive)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The user account is not active.");
        }

        database.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            Provider = discovery.Issuer,
            Subject = identity.Subject,
            UserId = user.Id,
            CreatedAt = now,
        });
        await database.SaveChangesAsync(cancellationToken);

        return user;
    }

    private static CookieOptions CookieOptions(bool secure) => new()
    {
        HttpOnly = true,
        Secure = secure,
        SameSite = SameSiteMode.Lax,
        Path = "/api/v1/auth/oidc",
        Expires = DateTimeOffset.UtcNow.AddMinutes(10),
    };

    private static string RandomToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
