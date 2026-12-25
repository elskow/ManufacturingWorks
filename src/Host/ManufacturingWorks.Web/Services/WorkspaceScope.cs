using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Services;

public sealed class WorkspaceScope : IDisposable
{
    private readonly SessionStore _session;
    private readonly IJSRuntime _js;
    private readonly ApiClient _api;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _loadedKey;
    private bool _disposed;

    public WorkspaceScope(SessionStore session, IJSRuntime js, ApiClient api)
    {
        this._session = session;
        this._js = js;
        this._api = api;
        session.Changed += HandleSessionChanged;
    }

    public event Action? Changed;

    public Guid? LegalEntityId { get; private set; }

    private string? ScopeKey =>
        _session.IsAuthenticated && _session.UserId is { } userId
            ? $"mw.workspace.entity:{_session.TenantId?.ToString("N") ?? "platform"}:{userId:N}"
            : null;

    public Guid? Resolve(IReadOnlyList<LegalEntity> entities)
    {
        var active = entities
            .Where(entity => string.Equals(entity.Status, "active", StringComparison.Ordinal))
            .ToArray();

        if (LegalEntityId is { } current && active.Any(entity => entity.Id == current))
        {
            return current;
        }

        return active.FirstOrDefault()?.Id;
    }

    public async Task<Guid?> ResolveAsync(
        IReadOnlyList<LegalEntity> entities,
        CancellationToken cancellationToken = default)
    {
        await RevalidateAsync(entities, cancellationToken);
        return Resolve(entities);
    }

    public void Remember(Guid? legalEntityId)
    {
        if (LegalEntityId == legalEntityId)
        {
            return;
        }

        LegalEntityId = legalEntityId;
        var key = ScopeKey;
        Changed?.Invoke();
        _ = PersistAsync(key, legalEntityId);
    }

    public async Task RevalidateAsync(
        IReadOnlyList<LegalEntity>? entities = null,
        CancellationToken cancellationToken = default)
    {
        var key = ScopeKey;

        if (key is null)
        {
            if (LegalEntityId is not null)
            {
                LegalEntityId = null;
                Changed?.Invoke();
            }

            return;
        }

        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (!string.Equals(_loadedKey, key, StringComparison.Ordinal))
            {
                _loadedKey = key;
                var observed = LegalEntityId;
                var stored = await ReadAsync(key, cancellationToken);

                if (LegalEntityId == observed && stored != LegalEntityId)
                {
                    LegalEntityId = stored;
                    Changed?.Invoke();
                }
            }

            var directory = entities;

            if (directory is null)
            {
                var result = await _api.GetAllAsync<LegalEntity>("legal-entities", cancellationToken);

                if (!result.Ok || result.Value is null)
                {
                    return;
                }

                directory = result.Value;
            }

            var active = directory
                .Where(entity => string.Equals(entity.Status, "active", StringComparison.Ordinal))
                .ToArray();

            if (LegalEntityId is { } current)
            {
                if (active.Any(entity => entity.Id == current))
                {
                    return;
                }

                LegalEntityId = null;
                await RemoveAsync(key, cancellationToken);
                Changed?.Invoke();
            }

            if (active.Length == 0)
            {
                return;
            }

            LegalEntityId = active[0].Id;
            await PersistAsync(key, LegalEntityId);
            Changed?.Invoke();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void HandleSessionChanged()
    {
        var key = ScopeKey;

        if (!string.Equals(_loadedKey, key, StringComparison.Ordinal))
        {
            _loadedKey = null;

            if (LegalEntityId is not null)
            {
                LegalEntityId = null;
                Changed?.Invoke();
            }
        }

        if (key is not null)
        {
            _ = SafeRevalidateAsync();
        }
    }

    private async Task SafeRevalidateAsync()
    {
        try
        {
            await RevalidateAsync();
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or ObjectDisposedException
            or InvalidOperationException
            or JSException
            or JSDisconnectedException)
        {
            return;
        }
    }

    private async Task PersistAsync(string? key, Guid? value)
    {
        if (key is null || _disposed)
        {
            return;
        }

        await CircuitClosed.IgnoreInteropAsync(() =>
            value is { } entityId
                ? _js.InvokeVoidAsync("localStorage.setItem", key, entityId.ToString("N")).AsTask()
                : _js.InvokeVoidAsync("localStorage.removeItem", key).AsTask());
    }

    private async Task<Guid?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        string? raw = null;

        await CircuitClosed.IgnoreInteropAsync(async () =>
        {
            raw = await _js.InvokeAsync<string?>("localStorage.getItem", cancellationToken, key);
        });

        return Guid.TryParse(raw, out var entityId) ? entityId : null;
    }

    private async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        await CircuitClosed.IgnoreInteropAsync(() =>
            _js.InvokeVoidAsync("localStorage.removeItem", cancellationToken, key).AsTask());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.Changed -= HandleSessionChanged;
    }
}
