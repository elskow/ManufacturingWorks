using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal sealed class ReportExportFilter : IEndpointFilter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var rawFormat = context.HttpContext.Request.Query["format"].ToString().Trim().ToLowerInvariant();

        if (rawFormat.Length == 0)
        {
            return result;
        }

        if (rawFormat is not ("csv" or "json"))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "format must be csv or json.",
                new Dictionary<string, string> { ["format"] = "csv or json." });
        }

        if (result is IStatusCodeHttpResult { StatusCode: >= 400 } || result is not IValueHttpResult { Value: { } value })
        {
            return result;
        }

        var reportKey = ReportKey(context.HttpContext.Request.Path);
        var timestamp = DateTimeOffset.UtcNow;

        if (rawFormat == "json")
        {
            var json = JsonSerializer.Serialize(value, JsonOptions);
            return Results.File(
                Encoding.UTF8.GetBytes(json),
                "application/json; charset=utf-8",
                CsvFormat.FileName(reportKey, "json", timestamp));
        }

        var csv = ReportCsv.Build(reportKey, value);
        return Results.File(
            Encoding.UTF8.GetBytes(csv),
            CsvFormat.ContentType,
            CsvFormat.FileName(reportKey, "csv", timestamp));
    }

    private static string ReportKey(PathString path)
    {
        var text = path.Value ?? "report";
        const string prefix = "/api/v1/reports/";

        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            text = text[prefix.Length..];
        }

        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => new string(part.Select(character => char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-').ToArray()).Trim('-'))
            .Where(part => part.Length > 0);

        return string.Join('-', parts) is { Length: > 0 } slug ? slug : "report";
    }
}
