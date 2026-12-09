namespace ManufacturingWorks.Web.Services;

public sealed class SessionStore
{
    private sealed record State(
        string? AccessToken,
        string? RefreshToken,
        DateTimeOffset AccessTokenExpiresAt,
        DateTimeOffset RefreshTokenExpiresAt,
        Guid? TenantId,
        Guid? UserId,
        Guid? SessionId,
        string? Email);

    private static readonly State Empty = new(null, null, default, default, null, null, null, null);

    private volatile State _state = Empty;

    public event Action? Changed;

    internal SemaphoreSlim RefreshGate { get; } = new(1, 1);

    public string? AccessToken => _state.AccessToken;

    public string? RefreshToken => _state.RefreshToken;

    public DateTimeOffset AccessTokenExpiresAt => _state.AccessTokenExpiresAt;

    public DateTimeOffset RefreshTokenExpiresAt => _state.RefreshTokenExpiresAt;

    public Guid? TenantId => _state.TenantId;

    public Guid? UserId => _state.UserId;

    public Guid? SessionId => _state.SessionId;

    public string? Email => _state.Email;

    public bool IsAuthenticated => _state.RefreshToken is not null;

    public void Begin(SessionResponse response, string email)
    {
        _state = new State(
            response.Tokens.AccessToken,
            response.Tokens.RefreshToken,
            response.Tokens.AccessTokenExpiresAt,
            response.Tokens.RefreshTokenExpiresAt,
            response.TenantId,
            response.UserId,
            response.Id,
            email);

        Changed?.Invoke();
    }

    public void UpdateTokens(SessionTokens tokens)
    {
        var current = _state;

        if (current.RefreshToken is null)
        {
            return;
        }

        _state = current with
        {
            AccessToken = tokens.AccessToken,
            RefreshToken = tokens.RefreshToken,
            AccessTokenExpiresAt = tokens.AccessTokenExpiresAt,
            RefreshTokenExpiresAt = tokens.RefreshTokenExpiresAt,
        };

        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_state == Empty)
        {
            return;
        }

        _state = Empty;
        Changed?.Invoke();
    }
}
