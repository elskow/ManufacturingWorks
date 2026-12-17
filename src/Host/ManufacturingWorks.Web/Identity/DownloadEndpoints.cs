using System.Net.Http.Headers;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Identity;

internal static class DownloadEndpoints
{
    private static readonly string[] AuditQueryKeys =
        ["actorUserId", "entityType", "entityId", "correlationId", "from", "to", "tenantId"];

    internal static IEndpointRouteBuilder MapDownloadEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/downloads/audit", async (
            HttpContext http,
            WebSessionStore sessions,
            IHttpClientFactory clients,
            CancellationToken cancellationToken) =>
        {
            if (!Guid.TryParse(http.User.FindFirst("sid")?.Value, out var sid)
                || sessions.Find(sid) is not { } session)
            {
                return Results.Unauthorized();
            }

            var query = new QueryString();

            foreach (var key in AuditQueryKeys)
            {
                if (http.Request.Query.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    query = query.Add(key, value.ToString());
                }
            }

            using var client = clients.CreateClient("auth");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"audit-records/export{query}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);

            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(ApiJson.Options, cancellationToken);
                var code = problem?.Code ?? "WEB_AUDIT_EXPORT_FAILED";
                var detail = problem is null ? "The export did not complete." : ExportDetail(problem);

                return Results.Redirect(
                    $"/audit?error={Uri.EscapeDataString(code)}&detail={Uri.EscapeDataString(detail)}");
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var fileName = response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                ?? $"audit-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.csv";

            return Results.Stream(stream, "text/csv; charset=utf-8", fileName);
        }).RequireAuthorization();

        return app;
    }

    private static string ExportDetail(ApiProblem problem)
    {
        if (problem.Fields.TryGetValue("rowCount", out var rowCount)
            && problem.Fields.TryGetValue("maxRows", out var maxRows))
        {
            return $"{problem.Detail} {rowCount} records match; the ceiling is {maxRows}.";
        }

        return problem.Message;
    }
}
