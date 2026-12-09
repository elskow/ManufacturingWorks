using System.Collections.Concurrent;

namespace ManufacturingWorks.Web.Services;

public sealed record WebSession(
    Guid SessionId,
    Guid? TenantId,
    Guid? UserId,
    string Email,
    string AccessToken,
    string RefreshToken,
    DateTimeOffset AccessTokenExpiresAt,
    DateTimeOffset RefreshTokenExpiresAt,
    DateTimeOffset ExpiresAt);

public sealed class WebSessionStore
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly ConcurrentDictionary<Guid, Entry> _sessions = new();

    public Guid Create(SessionResponse response, string email)
    {
        var id = Guid.NewGuid();

        _sessions[id] = new Entry(new WebSession(
            response.Id,
            response.TenantId,
            response.UserId,
            email,
            response.Tokens.AccessToken,
            response.Tokens.RefreshToken,
            response.Tokens.AccessTokenExpiresAt,
            response.Tokens.RefreshTokenExpiresAt,
            DateTimeOffset.UtcNow.Add(Lifetime)));

        return id;
    }

    public WebSession? Find(Guid id)
    {
        if (!_sessions.TryGetValue(id, out var entry))
        {
            return null;
        }

        var session = entry.Touch();

        if (session is null)
        {
            _sessions.TryRemove(id, out _);
        }

        return session;
    }

    public void UpdateTokens(Guid id, SessionTokens tokens)
    {
        if (_sessions.TryGetValue(id, out var entry))
        {
            entry.UpdateTokens(tokens);
        }
    }

    public void Remove(Guid id)
    {
        _sessions.TryRemove(id, out _);
    }

    private sealed class Entry(WebSession session)
    {
        private readonly Lock _gate = new();
        private WebSession _session = session;

        public WebSession? Touch()
        {
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow;

                if (_session.ExpiresAt <= now)
                {
                    return null;
                }

                _session = _session with { ExpiresAt = now.Add(Lifetime) };
                return _session;
            }
        }

        public void UpdateTokens(SessionTokens tokens)
        {
            lock (_gate)
            {
                _session = _session with
                {
                    AccessToken = tokens.AccessToken,
                    RefreshToken = tokens.RefreshToken,
                    AccessTokenExpiresAt = tokens.AccessTokenExpiresAt,
                    RefreshTokenExpiresAt = tokens.RefreshTokenExpiresAt,
                    ExpiresAt = DateTimeOffset.UtcNow.Add(Lifetime),
                };
            }
        }
    }
}
