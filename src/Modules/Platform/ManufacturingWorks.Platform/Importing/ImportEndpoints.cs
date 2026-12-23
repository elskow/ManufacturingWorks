using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Platform.Importing;

internal static class ImportEndpoints
{
    internal const int DefaultMaxBytes = 10 * 1024 * 1024;
    internal const int DefaultMaxRows = 20_000;

    internal const string Previewed = "previewed";
    internal const string Committing = "committing";
    internal const string Committed = "committed";
    internal const string Failed = "failed";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    internal static IResult Kinds(IEnumerable<IBulkImportHandler> handlers, ClaimsPrincipal principal)
    {
        _ = TenantSession(principal);
        var views = handlers
            .OrderBy(handler => handler.Kind, StringComparer.Ordinal)
            .Select(handler => new ImportKindView(
                handler.Kind,
                handler.Title,
                handler.Permission,
                handler.Columns,
                handler.RequiredColumns))
            .ToList();

        return Results.Ok(views);
    }

    internal static async Task<IResult> Preview(
        string kind,
        Guid? legalEntityId,
        HttpRequest request,
        PlatformDbContext database,
        IEnumerable<IBulkImportHandler> handlers,
        ClaimsPrincipal principal,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var session = TenantSession(principal);
        var handler = FindHandler(handlers, kind);
        session.Demand(handler.Permission);

        var maxBytes = configuration.GetValue("Import:MaxBytes", DefaultMaxBytes);
        var maxRows = configuration.GetValue("Import:MaxRows", DefaultMaxRows);
        var (fileName, text) = await ImportCsv.ReadAsync(request, maxBytes, cancellationToken);
        var parsed = ImportCsv.Parse(text, fileName, handler);

        if (parsed.Rows.Count > maxRows)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_ROW_LIMIT,
                $"The import has {parsed.Rows.Count} rows; the limit is {maxRows}.",
                new Dictionary<string, string>
                {
                    ["rowCount"] = parsed.Rows.Count.ToString(CultureInfo.InvariantCulture),
                    ["maxRows"] = maxRows.ToString(CultureInfo.InvariantCulture),
                });
        }

        var jobId = Guid.NewGuid();
        var context = new ImportContext(
            session.RequiredTenantId,
            session.UserId,
            request.HttpContext.TraceIdentifier,
            legalEntityId,
            jobId);
        var issues = SortIssues(await handler.ValidateAsync(context, parsed.Rows, cancellationToken));
        var counts = CountRows(parsed.Rows, issues);
        var now = DateTimeOffset.UtcNow;
        var job = new ImportJob
        {
            Id = jobId,
            TenantId = session.RequiredTenantId,
            Kind = handler.Kind,
            Status = Previewed,
            FileName = parsed.FileName,
            LegalEntityId = legalEntityId,
            Payload = text,
            RowCount = parsed.Rows.Count,
            ValidRowCount = counts.Valid,
            ErrorRowCount = counts.Errors,
            IssuesJson = SerializeIssues(issues),
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.ImportJobs.Add(job);
        await database.SaveChangesAsync(cancellationToken);

        var response = new ImportPreviewResponse(
            job.Id,
            job.Kind,
            job.Status,
            job.RowCount,
            job.ValidRowCount,
            job.ErrorRowCount,
            issues);

        return Results.Created($"/api/v1/imports/{job.Id}", response);
    }

    internal static async Task<IResult> Get(
        Guid jobId,
        PlatformDbContext database,
        IEnumerable<IBulkImportHandler> handlers,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = TenantSession(principal);
        var job = await database.ImportJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == session.RequiredTenantId && x.Id == jobId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No import job matches the identifier.");

        var handler = handlers.FirstOrDefault(candidate =>
            string.Equals(candidate.Kind, job.Kind, StringComparison.Ordinal));

        if (handler is not null)
        {
            session.Demand(handler.Permission);
        }

        return Results.Ok(ToJobResponse(job));
    }

    internal static async Task<IResult> Commit(
        Guid jobId,
        HttpRequest request,
        PlatformDbContext database,
        IEnumerable<IBulkImportHandler> handlers,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = TenantSession(principal);
        var idempotencyKey = request.IdempotencyKey();
        var job = await database.ImportJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == session.RequiredTenantId && x.Id == jobId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No import job matches the identifier.");

        var handler = FindHandler(handlers, job.Kind);
        session.Demand(handler.Permission);

        if (job.Status == Committed)
        {
            if (job.CommitIdempotencyKey == idempotencyKey)
            {
                return Results.Ok(ToCommitResponse(job, DeserializeIssues(job.IssuesJson)));
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_ALREADY_COMMITTED,
                "This import was already committed with a different idempotency key.",
                new Dictionary<string, string> { ["jobId"] = job.Id.ToString() });
        }

        var keyUsedByAnotherJob = await database.ImportJobs
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == job.TenantId
                    && x.Id != job.Id
                    && x.CommitIdempotencyKey == idempotencyKey,
                cancellationToken);

        if (keyUsedByAnotherJob)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key was already used for another import.",
                new Dictionary<string, string> { ["idempotencyKey"] = "Already used for another import." });
        }

        var parsed = ImportCsv.Parse(job.Payload, job.FileName, handler);
        var context = new ImportContext(
            job.TenantId,
            session.UserId,
            request.HttpContext.TraceIdentifier,
            job.LegalEntityId,
            job.Id);
        var issues = SortIssues(await handler.ValidateAsync(context, parsed.Rows, cancellationToken));

        if (issues.Count > 0)
        {
            var counts = CountRows(parsed.Rows, issues);
            var now = DateTimeOffset.UtcNow;
            var issuesJson = SerializeIssues(issues);
            await database.ImportJobs
                .Where(x => x.TenantId == job.TenantId && x.Id == job.Id)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, Failed)
                        .SetProperty(x => x.CommitIdempotencyKey, (string?)null)
                        .SetProperty(x => x.ValidRowCount, counts.Valid)
                        .SetProperty(x => x.ErrorRowCount, counts.Errors)
                        .SetProperty(x => x.IssuesJson, issuesJson)
                        .SetProperty(x => x.UpdatedAt, now),
                    cancellationToken);

            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                $"The import has {issues.Count} validation issues; review the job before committing.",
                new Dictionary<string, string>
                {
                    ["jobId"] = job.Id.ToString(),
                    ["errors"] = $"{issues.Count} issues; first: {FormatIssue(issues[0])}",
                });
        }

        var claimAt = DateTimeOffset.UtcNow;
        int claimed;

        try
        {
            claimed = await database.ImportJobs
                .Where(x => x.TenantId == job.TenantId
                    && x.Id == job.Id
                    && x.Status != Committed
                    && x.Status != Committing
                    && x.CommitIdempotencyKey == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, Committing)
                        .SetProperty(x => x.CommitIdempotencyKey, idempotencyKey)
                        .SetProperty(x => x.UpdatedAt, claimAt),
                    cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key was already used for another import.",
                new Dictionary<string, string> { ["idempotencyKey"] = "Already used for another import." });
        }

        if (claimed == 0)
        {
            var current = await database.ImportJobs
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == job.TenantId && x.Id == job.Id,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No import job matches the identifier.");

            if (current.Status == Committed)
            {
                if (current.CommitIdempotencyKey == idempotencyKey)
                {
                    return Results.Ok(ToCommitResponse(current, DeserializeIssues(current.IssuesJson)));
                }

                throw new Rejection(
                    RejectionCodes.PLATFORM_IMPORT_ALREADY_COMMITTED,
                    "This import was already committed with a different idempotency key.",
                    new Dictionary<string, string> { ["jobId"] = current.Id.ToString() });
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_IN_PROGRESS,
                "This import is already being committed.",
                new Dictionary<string, string> { ["jobId"] = current.Id.ToString() });
        }

        int imported;

        try
        {
            imported = await handler.ImportAsync(context, parsed.Rows, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await database.ImportJobs
                .Where(x => x.TenantId == job.TenantId
                    && x.Id == job.Id
                    && x.CommitIdempotencyKey == idempotencyKey)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, job.Status)
                        .SetProperty(x => x.CommitIdempotencyKey, (string?)null)
                        .SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow),
                    CancellationToken.None);
            throw;
        }
        catch (Exception exception)
        {
            var failure = exception is Rejection rejection
                ? new ImportIssue(0, "", rejection.Code, rejection.Message)
                : new ImportIssue(0, "", RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED, "The import could not be committed.");
            var now = DateTimeOffset.UtcNow;
            var issuesJson = SerializeIssues([failure]);
            await database.ImportJobs
                .Where(x => x.TenantId == job.TenantId
                    && x.Id == job.Id
                    && x.CommitIdempotencyKey == idempotencyKey)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, Failed)
                        .SetProperty(x => x.CommitIdempotencyKey, (string?)null)
                        .SetProperty(x => x.ErrorRowCount, job.RowCount)
                        .SetProperty(x => x.IssuesJson, issuesJson)
                        .SetProperty(x => x.UpdatedAt, now),
                    CancellationToken.None);
            throw;
        }

        var committedAt = DateTimeOffset.UtcNow;
        var committed = job with
        {
            Status = Committed,
            ImportedCount = imported,
            ValidRowCount = parsed.Rows.Count,
            ErrorRowCount = 0,
            IssuesJson = "[]",
            UpdatedAt = committedAt,
            CommittedAt = committedAt,
            CommitIdempotencyKey = idempotencyKey,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ImportJobs.Update(committed);
        database.AuditRecords.Add(new AuditRecord
        {
            Id = Guid.NewGuid(),
            TenantId = job.TenantId,
            LegalEntityId = job.LegalEntityId,
            ActorUserId = session.UserId,
            ScopeType = "tenant",
            ScopeId = job.TenantId,
            Action = "import.committed",
            EntityType = "ImportJob",
            EntityId = job.Id,
            AfterJson = JsonSerializer.Serialize(
                new
                {
                    jobId = job.Id,
                    kind = job.Kind,
                    fileName = job.FileName,
                    rowCount = job.RowCount,
                    importedCount = imported,
                    idempotencyKey,
                },
                JsonOptions),
            CorrelationId = request.HttpContext.TraceIdentifier,
            OccurredAt = committedAt,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(ToCommitResponse(committed, []));
    }

    private static SessionIdentity TenantSession(ClaimsPrincipal principal)
    {
        var session = principal.Session();

        if (session.IsPlatformOperator)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                "Bulk imports require a tenant session.");
        }

        return session;
    }

    private static IBulkImportHandler FindHandler(IEnumerable<IBulkImportHandler> handlers, string kind)
    {
        var normalized = kind.Trim().ToLowerInvariant();
        return handlers.FirstOrDefault(candidate =>
                   string.Equals(candidate.Kind, normalized, StringComparison.Ordinal))
               ?? throw new Rejection(
                   RejectionCodes.PLATFORM_IMPORT_KIND_UNKNOWN,
                   $"No import handler is registered for {kind}.");
    }

    private static (int Valid, int Errors) CountRows(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyList<ImportIssue> issues)
    {
        var issueRows = issues.Select(issue => issue.RowNumber).ToHashSet();
        var errors = rows.Count(row => issueRows.Contains(row.RowNumber));
        return (rows.Count - errors, errors);
    }

    private static IReadOnlyList<ImportIssue> SortIssues(IEnumerable<ImportIssue> issues) =>
        issues
            .OrderBy(issue => issue.RowNumber)
            .ThenBy(issue => issue.Field, StringComparer.Ordinal)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ToList();

    private static string SerializeIssues(IReadOnlyList<ImportIssue> issues) =>
        JsonSerializer.Serialize(issues, JsonOptions);

    private static IReadOnlyList<ImportIssue> DeserializeIssues(string json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<ImportIssue>>(json, JsonOptions) ?? [];

    private static string FormatIssue(ImportIssue issue) =>
        $"row {issue.RowNumber} {issue.Field}: {issue.Message}";

    private static ImportJobResponse ToJobResponse(ImportJob job) =>
        new(
            job.Id,
            job.Kind,
            job.Status,
            job.FileName,
            job.LegalEntityId,
            job.RowCount,
            job.ValidRowCount,
            job.ErrorRowCount,
            job.ImportedCount,
            DeserializeIssues(job.IssuesJson),
            job.CreatedByUserId,
            job.CreatedAt,
            job.UpdatedAt,
            job.CommittedAt);

    private static ImportCommitResponse ToCommitResponse(
        ImportJob job,
        IReadOnlyList<ImportIssue> issues) =>
        new(
            job.Id,
            job.Kind,
            job.Status,
            job.RowCount,
            job.ImportedCount,
            issues,
            job.CommittedAt);
}
