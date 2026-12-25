using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Platform.Control;

public static class AuditExportEndpoint
{
    internal const int DefaultMaxRows = 100_000;

    private const string HeaderLine =
        "\uFEFF\"Occurred\",\"Action\",\"EntityType\",\"EntityId\",\"ActorUserId\",\"ScopeType\",\"ScopeId\",\"LegalEntityId\",\"TenantId\",\"CorrelationId\",\"Before\",\"After\"\n";

    public static async Task<IResult> Handle(
        [AsParameters] AuditRecordQuery query,
        PlatformDbContext database,
        HttpContext httpContext,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var session = httpContext.User.Session();
        session.Demand(PlatformPermissions.AuditRead);

        if (query.From is { } from && query.To is { } to && from > to)
        {
            throw new Rejection(RejectionCodes.PLATFORM_AUDIT_RANGE_INVALID, "The start of the range is after its end.");
        }

        var maxRows = configuration.GetValue("Platform:AuditExportMaxRows", DefaultMaxRows);
        var records = await AuditRecords.ScopedAsync(database, query, session, cancellationToken);
        var count = await records.CountAsync(cancellationToken);

        if (count > maxRows)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_AUDIT_EXPORT_LIMIT,
                "The export would exceed the record ceiling.",
                new Dictionary<string, string>
                {
                    ["rowCount"] = count.ToString(CultureInfo.InvariantCulture),
                    ["maxRows"] = maxRows.ToString(CultureInfo.InvariantCulture)
                });
        }

        var response = httpContext.Response;
        response.ContentType = "text/csv; charset=utf-8";
        response.Headers.ContentDisposition =
            string.Create(CultureInfo.InvariantCulture, $"attachment; filename=\"audit-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.csv\"");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var body = response.Body;

        await WriteAsync(body, hash, HeaderLine, cancellationToken);

        await foreach (var record in records
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken))
        {
            await WriteAsync(body, hash, Row(record), cancellationToken);
        }

        var trailer =
            string.Create(CultureInfo.InvariantCulture, $"row_count,{count}\nsha256,{Convert.ToHexStringLower(hash.GetHashAndReset())}\n");

        await body.WriteAsync(Encoding.UTF8.GetBytes(trailer), cancellationToken);
        await body.FlushAsync(cancellationToken);

        return Results.Empty;
    }

    private static async Task WriteAsync(
        Stream body,
        IncrementalHash hash,
        string text,
        CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        hash.AppendData(bytes);
        await body.WriteAsync(bytes, cancellationToken);
    }

    private static string Row(AuditRecord record) =>
        string.Join(
            ',',
            new[]
            {
                Cell(record.OccurredAt.ToString("O", CultureInfo.InvariantCulture)),
                Cell(record.Action),
                Cell(record.EntityType),
                Cell(record.EntityId.ToString()),
                Cell(record.ActorUserId?.ToString() ?? ""),
                Cell(record.ScopeType),
                Cell(record.ScopeId?.ToString() ?? ""),
                Cell(record.LegalEntityId?.ToString() ?? ""),
                Cell(record.TenantId?.ToString() ?? ""),
                Cell(record.CorrelationId),
                Cell(record.BeforeJson ?? ""),
                Cell(record.AfterJson ?? "")
            }) + "\n";

    private static string Cell(string value)
    {
        var safe = value;

        if (safe.Length > 0 && (safe[0] == '=' || safe[0] == '+' || safe[0] == '@'))
        {
            safe = "'" + safe;
        }

        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
