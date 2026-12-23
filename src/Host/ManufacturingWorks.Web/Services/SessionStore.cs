using System.Text.Json;

namespace ManufacturingWorks.Web.Services;

public sealed class SessionStore(WebSessionStore webSessions)
{
    private sealed record State(
        string? AccessToken,
        string? RefreshToken,
        DateTimeOffset AccessTokenExpiresAt,
        DateTimeOffset RefreshTokenExpiresAt,
        Guid? TenantId,
        bool IsPlatformOperator,
        Guid? UserId,
        Guid? SessionId,
        string? Email,
        IReadOnlySet<string> Permissions);

    private static readonly State Empty = new(null, null, default, default, null, false, null, null, null, new HashSet<string>(StringComparer.Ordinal));

    private volatile State _state = Empty;

    private Guid? _sid;

    public event Action? Changed;

    internal SemaphoreSlim RefreshGate { get; } = new(1, 1);

    public string? AccessToken => _state.AccessToken;

    public string? RefreshToken => _state.RefreshToken;

    public DateTimeOffset AccessTokenExpiresAt => _state.AccessTokenExpiresAt;

    public DateTimeOffset RefreshTokenExpiresAt => _state.RefreshTokenExpiresAt;

    public Guid? TenantId => _state.TenantId;

    public bool IsPlatformOperator => _state.IsPlatformOperator;

    public Guid? UserId => _state.UserId;

    public Guid? SessionId => _state.SessionId;

    public string? Email => _state.Email;

    public bool IsAuthenticated => _state.RefreshToken is not null;

    public bool HasPermission(string permission) => _state.Permissions.Contains(permission);

    public void Adopt(WebSession webSession, Guid sid)
    {
        _sid = sid;

        var accessToken = ReadAccessToken(webSession.AccessToken);

        _state = new State(
            webSession.AccessToken,
            webSession.RefreshToken,
            webSession.AccessTokenExpiresAt,
            webSession.RefreshTokenExpiresAt,
            webSession.TenantId,
            accessToken.IsPlatformOperator,
            webSession.UserId,
            webSession.SessionId,
            webSession.Email,
            accessToken.Permissions);

        Changed?.Invoke();
    }

    public void UpdateTokens(SessionTokens tokens)
    {
        var current = _state;

        if (current.RefreshToken is null)
        {
            return;
        }

        var accessToken = ReadAccessToken(tokens.AccessToken);

        _state = current with
        {
            AccessToken = tokens.AccessToken,
            RefreshToken = tokens.RefreshToken,
            AccessTokenExpiresAt = tokens.AccessTokenExpiresAt,
            RefreshTokenExpiresAt = tokens.RefreshTokenExpiresAt,
            IsPlatformOperator = accessToken.IsPlatformOperator,
            Permissions = accessToken.Permissions,
        };

        if (_sid is { } sid)
        {
            webSessions.UpdateTokens(sid, tokens);
        }

        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_state == Empty)
        {
            return;
        }

        _sid = null;
        _state = Empty;
        Changed?.Invoke();
    }

    private static (IReadOnlySet<string> Permissions, bool IsPlatformOperator) ReadAccessToken(string? accessToken)
    {
        var permissions = new HashSet<string>(StringComparer.Ordinal);
        var isPlatformOperator = false;

        if (string.IsNullOrEmpty(accessToken))
        {
            return (permissions, isPlatformOperator);
        }

        var segments = accessToken.Split('.');

        if (segments.Length < 2)
        {
            return (permissions, isPlatformOperator);
        }

        try
        {
            var payload = segments[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');

            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));

            if (document.RootElement.TryGetProperty("scope", out var scope)
                && scope.ValueKind == JsonValueKind.String
                && string.Equals(scope.GetString(), "platform", StringComparison.Ordinal))
            {
                isPlatformOperator = true;
            }

            if (!document.RootElement.TryGetProperty("perm", out var claim))
            {
                return (permissions, isPlatformOperator);
            }

            if (claim.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in claim.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } permission)
                    {
                        permissions.Add(permission);
                    }
                }
            }
            else if (claim.ValueKind == JsonValueKind.String && claim.GetString() is { } single)
            {
                permissions.Add(single);
            }
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            permissions.Clear();
            isPlatformOperator = false;
        }

        return (permissions, isPlatformOperator);
    }
}
