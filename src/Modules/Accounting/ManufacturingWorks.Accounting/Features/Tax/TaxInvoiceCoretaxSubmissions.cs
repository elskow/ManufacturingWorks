using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class CoretaxSubmissionStatuses
{
    internal const string Pending = "pending";
    internal const string Submitted = "submitted";
    internal const string Accepted = "accepted";
    internal const string Rejected = "rejected";
    internal const string Failed = "failed";
    internal const string Cancelled = "cancelled";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Pending,
        Submitted,
        Accepted,
        Rejected,
        Failed,
        Cancelled
    };

    internal static readonly IReadOnlySet<string> Active = new HashSet<string>(StringComparer.Ordinal)
    {
        Pending,
        Submitted,
        Accepted
    };
}

internal sealed record CoretaxSubmissionView(
    Guid Id,
    Guid LegalEntityId,
    Guid TaxInvoiceId,
    string Provider,
    string Status,
    string PayloadSchema,
    string? ExternalSubmissionId,
    string? Message,
    Guid RequestedByActorId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? ClaimedAt,
    Guid? ClaimedByActorId,
    DateTimeOffset? CompletedAt,
    int AttemptCount,
    int Version);

internal sealed record CoretaxSubmissionDetailView(
    CoretaxSubmissionView Submission,
    EfakturExportView Payload);

internal sealed record CoretaxSubmissionResultRequest(
    string? Status,
    string? ExternalSubmissionId,
    string? Message);

internal static class CoretaxSubmissionOutbox
{
    internal const string RequestedType = "TaxInvoiceCoretaxSubmissionRequested";
    internal const string CompletedType = "TaxInvoiceCoretaxSubmissionCompleted";

    internal static void AddRequested(
        AccountingDbContext database,
        TaxInvoiceCoretaxSubmission submission,
        TaxInvoice invoice,
        DateTimeOffset now,
        string correlationId) =>
        Subledger.Publish(
            database,
            submission.TenantId,
            RequestedType,
            eventId => new
            {
                eventId,
                tenantId = submission.TenantId,
                legalEntityId = submission.LegalEntityId,
                submissionId = submission.Id,
                taxInvoiceId = submission.TaxInvoiceId,
                taxInvoiceNumber = invoice.Number,
                provider = submission.Provider,
                status = submission.Status,
                payloadSchema = submission.PayloadSchema,
                requestedAt = submission.RequestedAt,
                occurredAt = now
            },
            now,
            correlationId);

    internal static void AddCompleted(
        AccountingDbContext database,
        TaxInvoiceCoretaxSubmission submission,
        DateTimeOffset now,
        string correlationId) =>
        Subledger.Publish(
            database,
            submission.TenantId,
            CompletedType,
            eventId => new
            {
                eventId,
                tenantId = submission.TenantId,
                legalEntityId = submission.LegalEntityId,
                submissionId = submission.Id,
                taxInvoiceId = submission.TaxInvoiceId,
                provider = submission.Provider,
                status = submission.Status,
                externalSubmissionId = submission.ExternalSubmissionId,
                message = submission.Message,
                completedAt = submission.CompletedAt,
                occurredAt = now
            },
            now,
            correlationId);
}

internal static partial class TaxInvoicesEndpoints
{
    internal const string CoretaxProvider = "coretax";
    private const int MaxExternalSubmissionIdLength = 256;
    private const int MaxMessageLength = 1000;

    private static readonly JsonSerializerOptions CoretaxJson = new(JsonSerializerDefaults.Web);

    internal static async Task<IResult> RequestCoretaxSubmission(
        Guid taxInvoiceId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities, IItemCatalog itemCatalog, IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor, ClaimsPrincipal principal, HttpRequest request,
        HttpContext httpContext, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var fingerprint = Subledger.RequestFingerprint(new { TaxInvoiceId = taxInvoiceId, Provider = CoretaxProvider });

        if (await ReplayIfIdempotentAsync(database, scopeAuthorizer, tenantId, idempotencyKey, fingerprint, httpContext, cancellationToken) is { } replay)
        {
            return replay;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await Subledger.LockTaxInvoiceAsync(database, tenantId, taxInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.TaxSubmit, invoice.LegalEntityId, cancellationToken);
        if (await ReplayIfIdempotentAsync(database, scopeAuthorizer, tenantId, idempotencyKey, fingerprint, httpContext, cancellationToken) is { } raced)
        {
            return raced;
        }

        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);

        if (!string.Equals(entity.CountryCode, "ID", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(TaxInvoiceRejectionCodes.EfakturSellerNotIndonesian, "Coretax submission is available only for Indonesian legal entities.", "legalEntityId", invoice.LegalEntityId.ToString());
        }

        if (!invoice.SellerIsVatRegistered)
        {
            throw new Rejection(TaxInvoiceRejectionCodes.SellerNotVatRegistered, "The seller is not VAT registered (PKP) and cannot submit to Coretax.", "legalEntityId", invoice.LegalEntityId.ToString());
        }

        if (invoice.Status != TaxInvoiceStatuses.Issued)
        {
            throw new Rejection(TaxInvoiceRejectionCodes.StatusInvalid, "Only an issued tax invoice can be queued for Coretax submission.", "status", invoice.Status);
        }

        var active = await ActiveSubmissionAsync(database, tenantId, taxInvoiceId, cancellationToken);

        if (active is not null)
            throw ActiveSubmission(active.Id, active.Status);

        var lines = await InvoiceLinesAsync(database, tenantId, invoice.Id, cancellationToken);
        var itemCodes = await ItemCodesAsync(itemCatalog, tenantId, lines, cancellationToken);
        var payload = BuildEfakturView(invoice, lines, itemCodes);
        var submission = new TaxInvoiceCoretaxSubmission
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = invoice.LegalEntityId,
            TaxInvoiceId = invoice.Id,
            Provider = CoretaxProvider,
            Status = CoretaxSubmissionStatuses.Pending,
            PayloadSchema = EfakturSchema,
            PayloadJson = JsonSerializer.Serialize(payload, CoretaxJson),
            RequestedByActorId = session.UserId,
            RequestedAt = now,
            AttemptCount = 0,
            Version = 1
        };

        database.TaxInvoiceCoretaxSubmissions.Add(submission);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.TaxInvoiceCoretaxSubmission,
            fingerprint,
            submission.Id,
            now);
        CoretaxSubmissionOutbox.AddRequested(database, submission, invoice, now, correlationId);

        try
        {
            await Subledger.CommitAsync(database, transaction, "The tax invoice changed while the request was processed.", cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            if (await ReplayIfIdempotentAsync(database, scopeAuthorizer, tenantId, idempotencyKey, fingerprint, httpContext, cancellationToken) is { } replayed)
            {
                return replayed;
            }

            var nowActive = await ActiveSubmissionAsync(database, tenantId, taxInvoiceId, cancellationToken);

            throw nowActive is null
                ? new Rejection(RejectionCodes.ACCOUNTING_POSTING_CONFLICT, "The Coretax submission was requested concurrently under another identity.")
                : ActiveSubmission(nowActive.Id, nowActive.Status);
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.tax_invoice.coretax_submission_requested",
                nameof(TaxInvoiceCoretaxSubmission),
                submission.Id,
                submission.LegalEntityId,
                null,
                new
                {
                    submission.TaxInvoiceId,
                    submission.Provider,
                    submission.Status,
                    submission.PayloadSchema,
                    submission.RequestedAt
                }),
            cancellationToken);

        httpContext.SetVersionHeader(submission.Version);
        return Results.Created(
            $"/api/v1/tax-invoices/{taxInvoiceId}/coretax-submissions/{submission.Id}",
            View(submission));
    }

    internal static async Task<IResult> ListCoretaxSubmissions(
        Guid taxInvoiceId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal, HttpRequest request, string? status, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        await RequireReadableInvoiceAsync(database, scopeAuthorizer, tenantId, taxInvoiceId, cancellationToken);
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = WithStatus(
            database.TaxInvoiceCoretaxSubmissions.AsNoTracking().Where(x => x.TenantId == tenantId && x.TaxInvoiceId == taxInvoiceId),
            status);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        return await CoretaxSubmissionPageAsync(query, limit, cancellationToken);
    }

    internal static async Task<IResult> GetCoretaxSubmission(
        Guid taxInvoiceId, Guid submissionId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal, HttpContext http, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        await RequireReadableInvoiceAsync(database, scopeAuthorizer, tenantId, taxInvoiceId, cancellationToken);
        var submission = await database.TaxInvoiceCoretaxSubmissions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.TaxInvoiceId == taxInvoiceId && x.Id == submissionId, cancellationToken)
            ?? throw SubmissionNotFound();

        http.SetVersionHeader(submission.Version);
        return Results.Ok(View(submission));
    }

    internal static async Task<IResult> CancelCoretaxSubmission(
        Guid taxInvoiceId, Guid submissionId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail, IHttpContextAccessor httpContextAccessor, ClaimsPrincipal principal,
        HttpRequest request, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var tenantId = principal.Session().RequiredTenantId;
        var submission = await RequireSubmissionAsync(database, scopeAuthorizer, tenantId, submissionId, taxInvoiceId, true, cancellationToken);
        var version = request.RequireVersion(submission.Version);

        if (submission.Status is not (CoretaxSubmissionStatuses.Pending or CoretaxSubmissionStatuses.Submitted))
            throw StatusInvalid(submission.Status, "Only a pending or submitted Coretax submission can be cancelled.");

        var now = DateTimeOffset.UtcNow;
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var updated = submission with
        {
            Status = CoretaxSubmissionStatuses.Cancelled,
            Message = "Cancelled before completion.",
            CompletedAt = now,
            Version = version + 1
        };

        CoretaxSubmissionOutbox.AddCompleted(database, updated, now, correlationId);
        await CommitSubmissionAsync(
            database, auditTrail, submission, updated, "accounting.tax_invoice.coretax_submission_cancelled",
            new { submission.Status }, new { updated.Status, updated.Message, updated.CompletedAt }, httpContext, cancellationToken);
        return Results.Ok(View(updated));
    }

    internal static async Task<IResult> ListIntegrationCoretaxSubmissions(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, ClaimsPrincipal principal,
        HttpRequest request, string? status, Guid? legalEntityId, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        session.Demand(AccountingPermissions.TaxSubmit);
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = WithStatus(database.TaxInvoiceCoretaxSubmissions.AsNoTracking().Where(x => x.TenantId == tenantId), status);

        if (legalEntityId is { } entityId)
        {
            query = query.Where(x => x.LegalEntityId == entityId);
        }

        var candidateEntities = await query.Select(x => x.LegalEntityId).Distinct().OrderBy(x => x).ToListAsync(cancellationToken);
        var allowedEntities = await scopeAuthorizer.AllowedLegalEntityIds(AccountingPermissions.TaxSubmit, candidateEntities, cancellationToken);
        query = query.Where(x => allowedEntities.Contains(x.LegalEntityId));

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        return await CoretaxSubmissionPageAsync(query, limit, cancellationToken);
    }

    internal static async Task<IResult> GetIntegrationCoretaxSubmission(
        Guid submissionId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal, HttpContext http, CancellationToken cancellationToken)
    {
        var tenantId = principal.Session().RequiredTenantId;
        var submission = await RequireSubmissionAsync(database, scopeAuthorizer, tenantId, submissionId, null, false, cancellationToken);
        http.SetVersionHeader(submission.Version);
        return Results.Ok(Detail(submission));
    }

    internal static async Task<IResult> ClaimCoretaxSubmission(
        Guid submissionId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail, ClaimsPrincipal principal, HttpRequest request, HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var submission = await RequireSubmissionAsync(database, scopeAuthorizer, tenantId, submissionId, null, true, cancellationToken);
        var version = request.RequireVersion(submission.Version);

        if (submission.Status != CoretaxSubmissionStatuses.Pending)
            throw StatusInvalid(submission.Status, "Only a pending Coretax submission can be claimed.");

        var now = DateTimeOffset.UtcNow;
        var updated = submission with
        {
            Status = CoretaxSubmissionStatuses.Submitted,
            AttemptCount = submission.AttemptCount + 1,
            ClaimedAt = now,
            ClaimedByActorId = session.UserId,
            Version = version + 1
        };

        await CommitSubmissionAsync(
            database, auditTrail, submission, updated, "accounting.tax_invoice.coretax_submission_claimed",
            new { submission.Status, submission.AttemptCount },
            new { updated.Status, updated.AttemptCount, updated.ClaimedAt, updated.ClaimedByActorId },
            httpContext, cancellationToken);
        return Results.Ok(Detail(updated));
    }

    internal static async Task<IResult> CompleteCoretaxSubmission(
        Guid submissionId, CoretaxSubmissionResultRequest body, AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer, IAuditTrail auditTrail, IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal, HttpRequest request, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var tenantId = principal.Session().RequiredTenantId;
        var submission = await RequireSubmissionAsync(database, scopeAuthorizer, tenantId, submissionId, null, true, cancellationToken);
        var result = ResultStatus(body.Status);
        var externalId = OptionalText(body.ExternalSubmissionId, "externalSubmissionId", MaxExternalSubmissionIdLength);
        var message = OptionalText(body.Message, "message", MaxMessageLength);

        if (result == CoretaxSubmissionStatuses.Accepted && externalId is null)
            throw InvalidResult("externalSubmissionId is required when Coretax accepts a submission.", "externalSubmissionId");

        if ((result is CoretaxSubmissionStatuses.Rejected or CoretaxSubmissionStatuses.Failed) && message is null)
            throw InvalidResult("message is required when Coretax rejects or fails a submission.", "message");

        var targetExternalId = externalId ?? submission.ExternalSubmissionId;

        if (submission.Status is CoretaxSubmissionStatuses.Accepted or CoretaxSubmissionStatuses.Rejected or CoretaxSubmissionStatuses.Failed
            && submission.Status == result
            && submission.ExternalSubmissionId == targetExternalId
            && submission.Message == message)
        {
            httpContext.SetVersionHeader(submission.Version);
            return Results.Ok(View(submission));
        }

        var version = request.RequireVersion(submission.Version);

        if (submission.Status != CoretaxSubmissionStatuses.Submitted)
            throw StatusInvalid(submission.Status, "Only a submitted Coretax submission can be completed.");

        var now = DateTimeOffset.UtcNow;
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var updated = submission with
        {
            Status = result,
            ExternalSubmissionId = targetExternalId,
            Message = message,
            CompletedAt = now,
            Version = version + 1
        };

        CoretaxSubmissionOutbox.AddCompleted(database, updated, now, correlationId);
        await CommitSubmissionAsync(
            database, auditTrail, submission, updated, "accounting.tax_invoice.coretax_submission_completed",
            new { submission.Status },
            new { updated.Status, updated.ExternalSubmissionId, updated.Message, updated.CompletedAt },
            httpContext, cancellationToken);
        return Results.Ok(View(updated));
    }

    private static async Task<IResult?> ReplayIfIdempotentAsync(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, Guid tenantId,
        string idempotencyKey, string fingerprint, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var idempotent = await Subledger.FindIdempotencyAsync(
            database, tenantId, idempotencyKey, SubledgerOperations.TaxInvoiceCoretaxSubmission, fingerprint, cancellationToken);

        if (idempotent is null)
        {
            return null;
        }

        var submission = await RequireSubmissionAsync(database, scopeAuthorizer, tenantId, idempotent.DocumentId, null, false, cancellationToken);
        httpContext.SetVersionHeader(submission.Version);
        return Results.Ok(View(submission));
    }

    private static Task<TaxInvoiceCoretaxSubmission?> ActiveSubmissionAsync(
        AccountingDbContext database, Guid tenantId, Guid taxInvoiceId, CancellationToken cancellationToken) =>
        database.TaxInvoiceCoretaxSubmissions.AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.TaxInvoiceId == taxInvoiceId && x.Provider == CoretaxProvider
                    && (x.Status == CoretaxSubmissionStatuses.Pending || x.Status == CoretaxSubmissionStatuses.Submitted
                        || x.Status == CoretaxSubmissionStatuses.Accepted),
                cancellationToken);

    private static async Task<TaxInvoiceCoretaxSubmission> RequireSubmissionAsync(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, Guid tenantId,
        Guid submissionId, Guid? taxInvoiceId, bool tracking, CancellationToken cancellationToken)
    {
        IQueryable<TaxInvoiceCoretaxSubmission> query = tracking
            ? database.TaxInvoiceCoretaxSubmissions
            : database.TaxInvoiceCoretaxSubmissions.AsNoTracking();

        var submission = await query
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == submissionId && (taxInvoiceId == null || x.TaxInvoiceId == taxInvoiceId),
                cancellationToken)
            ?? throw SubmissionNotFound();

        await scopeAuthorizer.Demand(AccountingPermissions.TaxSubmit, submission.LegalEntityId, cancellationToken);
        return submission;
    }

    private static async Task CommitSubmissionAsync(
        AccountingDbContext database,
        IAuditTrail auditTrail,
        TaxInvoiceCoretaxSubmission submission,
        TaxInvoiceCoretaxSubmission updated,
        string action,
        object before,
        object after,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        database.Entry(submission).CurrentValues.SetValues(updated);
        await SaveSubmissionAsync(database, cancellationToken);
        await auditTrail.Append(
            new AuditEntry(action, nameof(TaxInvoiceCoretaxSubmission), updated.Id, updated.LegalEntityId, before, after),
            cancellationToken);
        httpContext.SetVersionHeader(updated.Version);
    }

    private static async Task SaveSubmissionAsync(AccountingDbContext database, CancellationToken cancellationToken)
    {
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The Coretax submission changed while the request was processed.");
        }
    }

    private static async Task<IResult> CoretaxSubmissionPageAsync(
        IQueryable<TaxInvoiceCoretaxSubmission> query, int limit, CancellationToken cancellationToken)
    {
        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var page = Paging.Meta(items, hasMore, x => x.Id);
        return Results.Ok(new PageView<CoretaxSubmissionView>(items.Select(View).ToList(), page));
    }

    private static CoretaxSubmissionView View(TaxInvoiceCoretaxSubmission submission) => new(
        submission.Id, submission.LegalEntityId, submission.TaxInvoiceId, submission.Provider, submission.Status,
        submission.PayloadSchema, submission.ExternalSubmissionId, submission.Message, submission.RequestedByActorId,
        submission.RequestedAt, submission.ClaimedAt, submission.ClaimedByActorId, submission.CompletedAt,
        submission.AttemptCount, submission.Version);

    private static CoretaxSubmissionDetailView Detail(TaxInvoiceCoretaxSubmission submission)
    {
        var payload = JsonSerializer.Deserialize<EfakturExportView>(submission.PayloadJson, CoretaxJson)
            ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_INVALID,
                "The stored Coretax payload is not valid.");

        return new CoretaxSubmissionDetailView(View(submission), payload);
    }

    private static IQueryable<TaxInvoiceCoretaxSubmission> WithStatus(
        IQueryable<TaxInvoiceCoretaxSubmission> query, string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return query;
        }

        var normalized = Status(status);
        return query.Where(x => x.Status == normalized);
    }

    private static string Status(string? value)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (!CoretaxSubmissionStatuses.All.Contains(normalized))
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_INVALID, "Unknown Coretax submission status.", "status", "Use pending, submitted, accepted, rejected, failed, or cancelled.");
        }

        return normalized;
    }

    private static string ResultStatus(string? value)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (normalized is not (CoretaxSubmissionStatuses.Accepted or CoretaxSubmissionStatuses.Rejected or CoretaxSubmissionStatuses.Failed))
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_INVALID, "The Coretax result status must be accepted, rejected, or failed.", "status", "accepted, rejected, or failed.");
        }

        return normalized;
    }

    private static string? OptionalText(string? value, string field, int maxLength)
    {
        var normalized = (value ?? "").Trim();

        if (normalized.Length == 0)
        {
            return null;
        }

        if (normalized.Length > maxLength)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_INVALID, $"{field} may not exceed {maxLength} characters.", field, $"At most {maxLength} characters.");
        }

        return normalized;
    }

    private static Rejection InvalidResult(string message, string field) =>
        new(RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_INVALID, message, field, "Required.");

    private static Rejection SubmissionNotFound() =>
        new(RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_NOT_FOUND, "No Coretax submission matches the identifier.");

    private static Rejection StatusInvalid(string status, string message) =>
        new(RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_STATUS_INVALID, message, "status", status);

    private static Rejection ActiveSubmission(Guid submissionId, string status) =>
        new(
            RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_ACTIVE,
            "The tax invoice already has an active or accepted Coretax submission.",
            new Dictionary<string, string>
            {
                ["submissionId"] = submissionId.ToString(),
                ["status"] = status
            });
}
