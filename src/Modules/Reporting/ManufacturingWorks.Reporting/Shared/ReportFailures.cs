using System.Text.Json;
using System.Text.Json.Nodes;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static class ReportFailures
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    internal static IResult ScopeForbidden<T>(T report, IReadOnlyCollection<Guid> legalEntityIds) =>
        ReportProblem(
            report,
            RejectionCodes.REPORTING_SCOPE_FORBIDDEN,
            "A single reporting.view assignment must cover every requested legal entity.",
            StatusCodes.Status403Forbidden,
            new Dictionary<string, string>
            {
                ["legalEntityIds"] = string.Join(", ", legalEntityIds),
            });

    internal static IResult SourceUnavailable<T>(T report) =>
        ReportProblem(
            report,
            RejectionCodes.REPORTING_SOURCE_UNAVAILABLE,
            "Accounting was unavailable for the reporting request.",
            StatusCodes.Status503ServiceUnavailable,
            null);

    private static IResult ReportProblem<T>(
        T report,
        string code,
        string detail,
        int status,
        IReadOnlyDictionary<string, string>? fields)
    {
        var body = JsonSerializer.SerializeToNode(report, SerializerOptions) as JsonObject
            ?? new JsonObject();
        body["type"] = "about:blank";
        body["title"] = code;
        body["status"] = status;
        body["code"] = code;
        body["detail"] = detail;

        if (fields is not null)
        {
            body["fields"] = JsonSerializer.SerializeToNode(fields, SerializerOptions);
        }

        return Results.Json(body, statusCode: status, contentType: "application/problem+json");
    }
}
