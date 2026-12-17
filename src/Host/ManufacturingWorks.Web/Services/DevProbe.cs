using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace ManufacturingWorks.Web.Services;

public sealed record DevHealth(
    string Live,
    string Ready,
    int Milliseconds,
    IReadOnlyDictionary<string, string> Dependencies,
    string? ApiPublicUrl);

public sealed class DevProbe(IConfiguration configuration, IHttpClientFactory clients)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

    public async Task<DevHealth> ReadAsync()
    {
        var baseUrl = (configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5099").TrimEnd('/');
        var publicUrl = configuration["Api:PublicUrl"];

        using var client = clients.CreateClient();
        client.Timeout = ProbeTimeout;

        var stopwatch = Stopwatch.StartNew();
        var live = await ReadAsync(client, $"{baseUrl}/health/live");
        var ready = await ReadAsync(client, $"{baseUrl}/health/ready");
        stopwatch.Stop();

        return new DevHealth(
            live?.Status ?? "unreachable",
            ready?.Status ?? "unreachable",
            (int)stopwatch.ElapsedMilliseconds,
            ready?.Dependencies ?? new Dictionary<string, string>(),
            string.IsNullOrWhiteSpace(publicUrl) ? null : publicUrl.TrimEnd('/'));
    }

    private static async Task<ApiHealth?> ReadAsync(HttpClient client, string url)
    {
        try
        {
            using var response = await client.GetAsync(url);
            return await response.Content.ReadFromJsonAsync<ApiHealth>();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    private sealed record ApiHealth(string Status, IReadOnlyDictionary<string, string>? Dependencies);
}
