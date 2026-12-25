using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ManufacturingWorks.Api.Demo;

internal sealed record DemoProblem(string? Code, string? Detail, int Status);

internal sealed class DemoException(string method, string path, DemoProblem problem)
    : Exception(string.Create(CultureInfo.InvariantCulture, $"{method} {path}: {problem.Code} {problem.Detail}"))
{
    public string Method { get; } = method;

    public string Path { get; } = path;

    public DemoProblem Problem { get; } = problem;
}

internal sealed class DemoApi : IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _client;

    private string? _email;
    private string? _password;
    private string? _accessToken;
    private Guid? _tenantId;
    private string? _scope;

    public DemoApi(Uri baseAddress)
    {
        _client = new HttpClient
        {
            BaseAddress = baseAddress,
            Timeout = TimeSpan.FromSeconds(120)
        };
    }

    public async Task SignInAsync(
        string signInEmail,
        string signInPassword,
        Guid? signInTenantId,
        string? signInScope,
        CancellationToken cancellationToken = default) =>
        await AuthenticateAsync(signInEmail, signInPassword, signInTenantId, signInScope, cancellationToken);

    public async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        var response = await SendCoreAsync(HttpMethod.Get, path, null, null, null, cancellationToken);
        return await ReadAsync<T>(HttpMethod.Get, path, response, cancellationToken)
            ?? throw new DemoException("GET", path, new DemoProblem(null, "The response body was empty.", 500));
    }

    public async Task<T?> TryGetAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        var response = await SendCoreAsync(HttpMethod.Get, path, null, null, null, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return default;
        }

        return await ReadAsync<T>(HttpMethod.Get, path, response, cancellationToken);
    }

    public async Task<IReadOnlyList<T>> GetAllAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        var items = new List<T>();
        string? cursor = null;

        for (var page = 0; page < 50; page++)
        {
            var url = string.IsNullOrEmpty(cursor)
                ? WithQuery(path, "limit=200")
                : WithQuery(path, "limit=200", "cursor=" + Uri.EscapeDataString(cursor));

            var response = await SendCoreAsync(HttpMethod.Get, url, null, null, null, cancellationToken);
            var body = await ReadAsync<DemoPage<T>>(HttpMethod.Get, url, response, cancellationToken);

            if (body?.Items is { Count: > 0 } rows)
            {
                items.AddRange(rows);
            }

            if (body?.Page is not { HasMore: true } meta || string.IsNullOrEmpty(meta.NextCursor))
            {
                return items;
            }

            cursor = meta.NextCursor;
        }

        return items;
    }

    public async Task<T> PostAsync<T>(
        string path,
        object body,
        string? idempotencyKey = null,
        int? ifMatch = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendCoreAsync(HttpMethod.Post, path, body, idempotencyKey, ifMatch, cancellationToken);
        return await ReadAsync<T>(HttpMethod.Post, path, response, cancellationToken)
            ?? throw new DemoException("POST", path, new DemoProblem(null, "The response body was empty.", 500));
    }

    public async Task<(T? Value, DemoProblem? Problem)> TryPostAsync<T>(
        string path,
        object body,
        string? idempotencyKey = null,
        int? ifMatch = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendCoreAsync(HttpMethod.Post, path, body, idempotencyKey, ifMatch, cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            return (await ReadAsync<T>(HttpMethod.Post, path, response, cancellationToken), null);
        }

        var problem = await ReadProblemAsync(HttpMethod.Post, path, response, cancellationToken);
        return (default, problem);
    }

    public async Task<T> PatchAsync<T>(
        string path,
        object body,
        string? idempotencyKey = null,
        int? ifMatch = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendCoreAsync(HttpMethod.Patch, path, body, idempotencyKey, ifMatch, cancellationToken);
        return await ReadAsync<T>(HttpMethod.Patch, path, response, cancellationToken)
            ?? throw new DemoException("PATCH", path, new DemoProblem(null, "The response body was empty.", 500));
    }

    public async Task SendAsync(
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null,
        int? ifMatch = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendCoreAsync(method, path, body, idempotencyKey, ifMatch, cancellationToken);

        try
        {
            await EnsureSuccessAsync(method, path, response, cancellationToken);
        }
        finally
        {
            response.Dispose();
        }
    }

    public void Dispose() => _client.Dispose();

    private async Task AuthenticateAsync(
        string signInEmail,
        string signInPassword,
        Guid? signInTenantId,
        string? signInScope,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            email = signInEmail,
            password = signInPassword,
            tenantId = signInTenantId,
            scope = signInScope
        };

        var response = await SendRawAsync(HttpMethod.Post, "/api/v1/sessions", body, null, null, cancellationToken);
        var session = await ReadAsync<DemoSession>(HttpMethod.Post, "/api/v1/sessions", response, cancellationToken);

        var token = session?.Tokens?.AccessToken;

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new DemoException("POST", "/api/v1/sessions", new DemoProblem("PLATFORM_SESSION_MISSING", "Sign-in returned no access token.", 401));
        }

        _accessToken = token;
        _email = signInEmail;
        _password = signInPassword;
        _tenantId = signInTenantId;
        _scope = signInScope;
    }

    private async Task<HttpResponseMessage> SendCoreAsync(
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
        int? ifMatch,
        CancellationToken cancellationToken)
    {
        var response = await SendRawAsync(method, path, body, idempotencyKey, ifMatch, cancellationToken);

        if (response.StatusCode != HttpStatusCode.Unauthorized
            || _email is null
            || _password is null
            || path.StartsWith("/api/v1/sessions", StringComparison.Ordinal))
        {
            return response;
        }

        response.Dispose();
        await AuthenticateAsync(_email, _password, _tenantId, _scope, cancellationToken);

        return await SendRawAsync(method, path, body, idempotencyKey, ifMatch, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendRawAsync(
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
        int? ifMatch,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);

        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, body.GetType(), SerializerOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (!string.IsNullOrEmpty(idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is { } version)
        {
            request.Headers.TryAddWithoutValidation("If-Match", version.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(_accessToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }

        return await _client.SendAsync(request, cancellationToken);
    }

    private async Task<T?> ReadAsync<T>(
        HttpMethod method,
        string path,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureSuccessAsync(method, path, response, cancellationToken);

            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return default;
            }

            if (response.Content.Headers.ContentLength == 0)
            {
                return default;
            }

            return await response.Content.ReadFromJsonAsync<T>(SerializerOptions, cancellationToken);
        }
        finally
        {
            response.Dispose();
        }
    }

    private async Task EnsureSuccessAsync(
        HttpMethod method,
        string path,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var problem = await ReadProblemAsync(method, path, response, cancellationToken);
        throw new DemoException(method.Method, path, problem);
    }

    private static async Task<DemoProblem> ReadProblemAsync(
        HttpMethod method,
        string path,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        var fallback = new DemoProblem(null, $"{method.Method} {path} answered {status} {response.ReasonPhrase}.", status);

        try
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType;

            if (mediaType is "application/problem+json" or "application/json")
            {
                var problem = await response.Content.ReadFromJsonAsync<DemoProblemBody>(SerializerOptions, cancellationToken);

                if (problem is not null)
                {
                    return new DemoProblem(problem.Code, problem.Detail, problem.Status ?? status);
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return fallback;
        }

        return fallback;
    }

    private static string WithQuery(string path, params string[] parameters)
    {
        var separator = path.Contains('?') ? '&' : '?';
        return string.Concat(path, separator, string.Join('&', parameters));
    }

    private sealed record DemoProblemBody(
        string? Type,
        string? Title,
        int? Status,
        string? Detail,
        string? Instance,
        string? Code,
        string? TraceId);
}
