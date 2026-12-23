using System.Globalization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed record DocumentSeriesQuery(string? Cursor, int? Limit);

public sealed record DocumentSeriesPatchRequest(string? Prefix, int? NextNumber);

public sealed record DocumentSeriesCreateRequest(
    Guid LegalEntityId,
    string? Module,
    string? DocumentType,
    int? Year,
    string? Prefix,
    bool? Financial);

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
        IPermissionEvaluator evaluator,
        IScopeAuthorizer authorizer,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = httpContext.User.Session();
        session.Demand("platform.series.manage");
        await authorizer.DemandScope("platform.series.manage", ScopeType.Tenant, session.RequiredTenantId, cancellationToken);

        var limit = query.Limit ?? 50;

        if (limit is < 1 or > 200)
        {
            throw new Rejection(RejectionCodes.PLATFORM_PAGE_SIZE_EXCEEDED, "The page size must be between 1 and 200.");
        }

        var series = database.DocumentSeries.AsNoTracking();

        if (!session.IsPlatformOperator)
        {
            var tenantId = session.RequiredTenantId;
            var entityIds = await database.DocumentSeries
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId)
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowed = new List<Guid>();

            foreach (var entityId in entityIds)
            {
                var decision = await evaluator.Evaluate(
                    new PermissionRequest("platform.series.manage", ScopeType.LegalEntity, entityId),
                    cancellationToken);

                if (decision.Permitted)
                {
                    allowed.Add(entityId);
                }
            }

            series = series.Where(x => x.TenantId == tenantId && allowed.Contains(x.LegalEntityId));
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

public static class DocumentSeriesCreateEndpoint
{
    public static async Task<IResult> Handle(
        DocumentSeriesCreateRequest body,
        PlatformDbContext database,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A document series requires a legal entity, module, document type, year, and prefix.");
        }

        var session = httpContext.User.Session();
        var tenantId = session.RequiredTenantId;

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand("platform.series.manage", body.LegalEntityId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SCOPE_FORBIDDEN, "The legal entity is inactive.");
        }

        var module = (body.Module ?? "").Trim();

        if (module.Length is 0 or > 48)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "module is required and may not exceed 48 characters.",
                new Dictionary<string, string> { ["module"] = "Required, at most 48 characters." });
        }

        var documentType = (body.DocumentType ?? "").Trim();

        if (documentType.Length is 0 or > 64)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "documentType is required and may not exceed 64 characters.",
                new Dictionary<string, string> { ["documentType"] = "Required, at most 64 characters." });
        }

        var currentYear = DocumentSeriesProvisioning.Year(entity.TimeZone, DateTimeOffset.UtcNow);

        if (body.Year is not { } year || year < currentYear)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "year must be the current or a future year.",
                new Dictionary<string, string> { ["year"] = $"On or after {currentYear}." });
        }

        DocumentSeriesPatchEndpoint.ValidatePrefix(body.Prefix ?? "");
        var prefix = body.Prefix!;
        var duplicate = await database.DocumentSeries
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Module == module
                    && x.DocumentType == documentType
                    && x.Year == year,
                cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_DOCUMENT_SERIES_DUPLICATE,
                "A document series already exists for the legal entity, module, document type, and year.",
                new Dictionary<string, string> { ["documentType"] = documentType, ["year"] = year.ToString(CultureInfo.InvariantCulture) });
        }

        var series = new DocumentSeries
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Version = 1,
            Module = module,
            DocumentType = documentType,
            Prefix = prefix,
            Year = year,
            NextNumber = 1,
            Financial = body.Financial ?? false,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.DocumentSeries.Add(series);
        TenancySupport.AddDocumentSeriesConfiguredEvent(database, httpContext, series);

        try
        {
            await database.SaveChangesAsync(cancellationToken);

            await auditTrail.Append(
                new AuditEntry(
                    "document-series.create",
                    "document_series",
                    series.Id,
                    series.LegalEntityId,
                    null,
                    DocumentSeriesPatchEndpoint.ToResponse(series)),
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_DOCUMENT_SERIES_DUPLICATE,
                "A document series already exists for the legal entity, module, document type, and year.",
                new Dictionary<string, string> { ["documentType"] = documentType, ["year"] = year.ToString(CultureInfo.InvariantCulture) });
        }

        httpContext.SetVersionHeader(series.Version);
        return Results.Created(
            $"/api/v1/document-series/{series.Id}",
            DocumentSeriesPatchEndpoint.ToResponse(series));
    }
}

public static class DocumentSeriesPatchEndpoint
{
    public static async Task<IResult> Handle(
        Guid documentSeriesId,
        DocumentSeriesPatchRequest request,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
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

        if (!session.IsPlatformOperator)
        {
            await scopeAuthorizer.Demand("platform.series.manage", series.LegalEntityId, cancellationToken);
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

        TenancySupport.AddDocumentSeriesConfiguredEvent(database, httpContext, result);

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

    internal static void ValidatePrefix(string prefix)
    {
        if (prefix.Length is 0 or > 8 || prefix.Any(character => !char.IsAsciiLetterUpper(character) && !char.IsAsciiDigit(character)))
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

        if (nextNumber > 99_999_999)
        {
            throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_EXHAUSTED, "The document series cannot exceed eight digits.");
        }

        if (currentNumber > 1 && nextNumber < currentNumber)
        {
            throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_IN_USE, "The next number cannot move backwards after the series allocated a document.");
        }
    }
}
