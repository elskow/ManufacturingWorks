using System.Globalization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed record DocumentSeriesQuery(string? Cursor, int? Limit);

public sealed record DocumentSeriesPatchRequest(string? Prefix, int? NextNumber);

public sealed record DocumentSeriesResponse(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    string Module,
    string DocumentType,
    string Prefix,
    int Year,
    int NextNumber,
    bool Financial);

public static class DocumentSeriesListEndpoint
{
    public static async Task<IResult> Handle(
        [AsParameters] DocumentSeriesQuery query,
        PlatformDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = httpContext.User.Session();
        session.Demand("platform.series.manage");

        var limit = query.Limit ?? 50;

        if (limit is < 1 or > 200)
        {
            throw new Rejection(RejectionCodes.PLATFORM_PAGE_SIZE_EXCEEDED, "The page size must be between 1 and 200.");
        }

        var series = database.DocumentSeries.AsNoTracking();

        if (!session.IsPlatformOperator)
        {
            var tenantId = session.RequiredTenantId;
            series = series.Where(x => x.TenantId == tenantId);
        }

        if (!string.IsNullOrEmpty(query.Cursor))
        {
            var cursorId = ParseCursor(query.Cursor);
            series = series.Where(x => x.Id.CompareTo(cursorId) > 0);
        }

        var rows = await series
            .OrderBy(x => x.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        var items = rows.Select(DocumentSeriesPatchEndpoint.ToResponse).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? rows[^1].Id.ToString("N") : null;

        return Results.Ok(new DocumentSeriesPage(items, new PageMetaView(nextCursor, hasMore)));
    }

    private static Guid ParseCursor(string cursor) =>
        Guid.TryParse(cursor, out var id)
            ? id
            : throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid.");
}

public sealed record DocumentSeriesPage(IReadOnlyList<DocumentSeriesResponse> Items, PageMetaView Page);

public static class DocumentSeriesPatchEndpoint
{
    public static async Task<IResult> Handle(
        Guid documentSeriesId,
        DocumentSeriesPatchRequest request,
        PlatformDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var session = httpContext.User.Session();
        session.Demand("platform.series.manage");

        var ifMatch = httpContext.Request.Headers["If-Match"].ToString();
        var expectedVersion = ParseVersion(ifMatch);
        var series = await database.DocumentSeries
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == documentSeriesId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The document series does not exist.");

        if (!session.IsPlatformOperator && series.TenantId != session.RequiredTenantId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The document series does not exist.");
        }

        if (series.Version != expectedVersion)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The document series version does not match the If-Match header.");
        }

        if (request.Prefix is not null)
        {
            ValidatePrefix(request.Prefix);

            if (series.NextNumber > 1 && request.Prefix != series.Prefix)
            {
                throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_IN_USE, "The prefix cannot change after the series allocated a document.");
            }
        }

        if (request.NextNumber is { } nextNumber)
        {
            ValidateNextNumber(nextNumber, series.NextNumber);
        }

        if (request.Prefix is null && request.NextNumber is null)
        {
            httpContext.SetVersionHeader(series.Version);
            return Results.Ok(ToResponse(series));
        }

        var prefix = request.Prefix ?? series.Prefix;
        var number = request.NextNumber ?? series.NextNumber;
        var before = ToResponse(series);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.DocumentSeries
            .Where(x => x.Id == documentSeriesId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Prefix, prefix)
                    .SetProperty(x => x.NextNumber, number)
                    .SetProperty(x => x.Version, expectedVersion + 1),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The document series version does not match the If-Match header.");
        }

        var result = series with
        {
            Prefix = prefix,
            NextNumber = number,
            Version = expectedVersion + 1,
        };

        await auditTrail.Append(
            new AuditEntry("document-series.update", "document_series", series.Id, series.LegalEntityId, before, ToResponse(result)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(result.Version);
        return Results.Ok(ToResponse(result));
    }

    internal static DocumentSeriesResponse ToResponse(DocumentSeries series) => new(
        series.Id,
        series.Version,
        series.LegalEntityId,
        series.Module,
        series.DocumentType,
        series.Prefix,
        series.Year,
        series.NextNumber,
        series.Financial);

    private static int ParseVersion(string? ifMatch)
    {
        var value = ifMatch?.Trim();

        if (value is not null && value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..];
        }

        value = value?.Trim('"');

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version >= 1
            ? version
            : throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "If-Match must carry the current version of the document series.");
    }

    private static void ValidatePrefix(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A document series prefix is required.");
        }

        if (prefix.Length > 8 || prefix.Any(character => !char.IsAsciiLetterUpper(character) && !char.IsAsciiDigit(character)))
        {
            throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_PREFIX_INVALID, "A document series prefix is 1 to 8 uppercase letters or digits.");
        }
    }

    private static void ValidateNextNumber(int nextNumber, int currentNumber)
    {
        if (nextNumber < 1)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The next number must be at least 1.");
        }

        if (nextNumber > 999_999)
        {
            throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_EXHAUSTED, "The document series cannot exceed six digits.");
        }

        if (currentNumber > 1 && nextNumber < currentNumber)
        {
            throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_IN_USE, "The next number cannot move backwards after the series allocated a document.");
        }
    }
}
