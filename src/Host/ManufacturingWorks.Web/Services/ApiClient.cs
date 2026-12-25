using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ManufacturingWorks.Web.Services;

public sealed class ApiClient(HttpClient http, SessionStore session)
{
    public const int MaxExportRows = 20_000;

    public async Task<ApiResponse<T>> GetAsync<T>(string path, CancellationToken cancellationToken = default) =>
        await SendWithRefreshAsync<T>(() => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);

    public Task<ApiResponse<T>> PostAsync<T>(
        string path,
        object? body = null,
        string? idempotencyKey = null,
        int? ifMatch = null,
        CancellationToken cancellationToken = default) =>
        SendWithRefreshAsync<T>(
            () => Build(HttpMethod.Post, path, body, idempotencyKey, ifMatch),
            cancellationToken);

    public Task<ApiResponse<T>> PutAsync<T>(
        string path,
        object body,
        int? ifMatch = null,
        CancellationToken cancellationToken = default) =>
        SendWithRefreshAsync<T>(
            () => Build(HttpMethod.Put, path, body, null, ifMatch),
            cancellationToken);

    public Task<ApiResponse<T>> PatchAsync<T>(
        string path,
        object body,
        int ifMatch,
        CancellationToken cancellationToken = default) =>
        SendWithRefreshAsync<T>(
            () => Build(HttpMethod.Patch, path, body, null, ifMatch),
            cancellationToken);

    public async Task<ApiResponse> DeleteAsync(
        string path,
        int? ifMatch = null,
        CancellationToken cancellationToken = default)
    {
        var result = await SendWithRefreshAsync<JsonElement>(
            () => Build(HttpMethod.Delete, path, null, null, ifMatch),
            cancellationToken);

        return new ApiResponse(result.Ok, result.Status, result.Problem);
    }

    public Task<ApiResponse<SalesPricePreview>> PreviewSalesPriceAsync(
        SalesPricePreviewRequest request,
        CancellationToken cancellationToken = default) =>
        PostAsync<SalesPricePreview>("sales/pricing-preview", request, cancellationToken: cancellationToken);

    public Task<ApiResponse<byte[]>> GetBytesAsync(string path, CancellationToken cancellationToken = default) =>
        SendWithRefreshAsync<byte[]>(
            () => new HttpRequestMessage(HttpMethod.Get, path),
            ReadBytesAsync,
            cancellationToken);

    public Task<ApiResponse<T>> PostFileAsync<T>(
        string path,
        string fileName,
        string contentType,
        byte[] content,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken = default) =>
        SendWithRefreshAsync<T>(
            () =>
            {
                var multipart = new MultipartFormDataContent();

                foreach (var field in fields)
                {
                    multipart.Add(new StringContent(field.Value), field.Key);
                }

                var file = new ByteArrayContent(content);
                file.Headers.ContentType = new MediaTypeHeaderValue(
                    string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
                multipart.Add(file, "file", fileName);

                return new HttpRequestMessage(HttpMethod.Post, path) { Content = multipart };
            },
            cancellationToken);

    public async Task<ApiResponse<List<T>>> GetAllAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        var (response, _) = await GetAllPagesAsync<T>(path, null, cancellationToken);
        return response;
    }

    public async Task<List<LotView>> GetLotsAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var result = await GetAllAsync<LotView>($"lots?itemId={itemId}", cancellationToken);
        return result.Ok && result.Value is not null ? result.Value : [];
    }

    public async Task<List<SerialView>> GetSerialsAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var result = await GetAllAsync<SerialView>($"serials?itemId={itemId}", cancellationToken);
        return result.Ok && result.Value is not null ? result.Value : [];
    }

    public async Task<ApiResponse<RowBatch<T>>> GetAllAsync<T>(
        string path,
        int maxRows,
        CancellationToken cancellationToken = default)
    {
        var (response, truncated) = await GetAllPagesAsync<T>(path, maxRows, cancellationToken);

        return response.Ok && response.Value is not null
            ? new ApiResponse<RowBatch<T>>(true, response.Status, new RowBatch<T>(response.Value, truncated), null)
            : new ApiResponse<RowBatch<T>>(false, response.Status, null, response.Problem);
    }

    private async Task<(ApiResponse<List<T>> Response, bool Truncated)> GetAllPagesAsync<T>(
        string path,
        int? maxRows,
        CancellationToken cancellationToken)
    {
        var all = new List<T>();
        string? cursor = null;

        while (maxRows is null || all.Count < maxRows)
        {
            var separator = path.Contains('?') ? "&" : "?";
            var limit = maxRows is { } cap ? Math.Min(200, cap - all.Count) : 200;
            var url = cursor is null
                ? $"{path}{separator}limit={limit}"
                : $"{path}{separator}limit={limit}&cursor={Uri.EscapeDataString(cursor)}";

            var result = await GetAsync<Page<T>>(url, cancellationToken);

            if (!result.Ok || result.Value is null)
            {
                return (new ApiResponse<List<T>>(false, result.Status, null, result.Problem), false);
            }

            all.AddRange(result.Value.Items);
            cursor = result.Value.Meta.HasMore ? result.Value.Meta.NextCursor : null;

            if (cursor is null)
            {
                return (new ApiResponse<List<T>>(true, 200, all, null), false);
            }
        }

        return (new ApiResponse<List<T>>(true, 200, all, null), true);
    }

    private static HttpRequestMessage Build(HttpMethod method, string path, object? body, string? idempotencyKey, int? ifMatch)
    {
        var request = new HttpRequestMessage(method, path);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: ApiJson.Options);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is { } version)
        {
            request.Headers.TryAddWithoutValidation("If-Match", version.ToString(CultureInfo.InvariantCulture));
        }

        return request;
    }

    private Task<ApiResponse<T>> SendWithRefreshAsync<T>(Func<HttpRequestMessage> factory, CancellationToken cancellationToken) =>
        SendWithRefreshAsync(factory, ReadJsonAsync<T>, cancellationToken);

    private async Task<ApiResponse<T>> SendWithRefreshAsync<T>(
        Func<HttpRequestMessage> factory,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> readSuccess,
        CancellationToken cancellationToken)
    {
        var token = session.AccessToken;
        var first = await SendOnceAsync<T>(factory(), token, readSuccess, cancellationToken);

        if (first.Status != (int)HttpStatusCode.Unauthorized || session.RefreshToken is null)
        {
            return first;
        }

        await session.RefreshGate.WaitAsync(cancellationToken);

        try
        {
            if (session.RefreshToken is null)
            {
                return first;
            }

            if (session.AccessToken == token && !await RefreshAsync(cancellationToken))
            {
                session.Clear();
                return first;
            }
        }
        finally
        {
            session.RefreshGate.Release();
        }

        return await SendOnceAsync<T>(factory(), session.AccessToken, readSuccess, cancellationToken);
    }

    private async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        var refreshToken = session.RefreshToken;

        if (refreshToken is null)
        {
            return false;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "sessions/refresh")
        {
            Content = JsonContent.Create(new { refreshToken }, options: ApiJson.Options)
        };

        var result = await SendOnceAsync<SessionTokens>(request, null, ReadJsonAsync<SessionTokens>, cancellationToken);

        if (!result.Ok || result.Value is null)
        {
            return false;
        }

        session.UpdateTokens(result.Value);
        return true;
    }

    private async Task<ApiResponse<T>> SendOnceAsync<T>(
        HttpRequestMessage request,
        string? token,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> readSuccess,
        CancellationToken cancellationToken)
    {
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var problem = await ReadProblemAsync(response, cancellationToken);
                return new ApiResponse<T>(false, (int)response.StatusCode, default, problem);
            }

            var value = await readSuccess(response, cancellationToken);
            return new ApiResponse<T>(true, (int)response.StatusCode, value, null);
        }
        catch (HttpRequestException)
        {
            return new ApiResponse<T>(false, 0, default, new ApiProblem(
                "WEB_API_UNREACHABLE",
                "The service may be having a moment. Check your connection and try again.",
                0,
                new Dictionary<string, string>()));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResponse<T>(false, 0, default, new ApiProblem(
                "WEB_API_TIMEOUT",
                "The service is taking too long to answer. Try again in a few seconds.",
                0,
                new Dictionary<string, string>()));
        }
        catch (JsonException)
        {
            return new ApiResponse<T>(false, 0, default, new ApiProblem(
                "WEB_API_RESPONSE_INVALID",
                "Something went wrong while loading this data. Try again.",
                0,
                new Dictionary<string, string>()));
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return default;
        }

        return await response.Content.ReadFromJsonAsync<T>(ApiJson.Options, cancellationToken);
    }

    private static async Task<byte[]?> ReadBytesAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadAsByteArrayAsync(cancellationToken);

    private static async Task<ApiProblem> ReadProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;

        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            var code = String(root, "code") ?? String(root, "title") ?? $"HTTP_{status}";
            var detail = String(root, "detail") ?? String(root, "title") ?? response.ReasonPhrase ?? "The request failed.";
            var fields = new Dictionary<string, string>();

            if (root.TryGetProperty("fields", out var fieldElement) && fieldElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in fieldElement.EnumerateObject())
                {
                    fields[field.Name] = field.Value.ValueKind == JsonValueKind.String
                        ? field.Value.GetString() ?? ""
                        : field.Value.ToString();
                }
            }

            return new ApiProblem(code, detail, status, fields);
        }
        catch (JsonException)
        {
            return new ApiProblem($"HTTP_{status}", "Something didn't work. Try again.", status, new Dictionary<string, string>());
        }
    }

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
