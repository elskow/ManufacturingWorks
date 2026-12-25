using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal const string RevisionHeader = "X-Quotation-Revision-Id";

    internal static async Task<IResult> CreateRevision(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        request.RequireVersion(quotation.Version);
        var currentReference = await QuotationQueries.CurrentRevisionAsync(database, tenantId, quotation, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
        var current = await QuotationQueries.LockRevisionAsync(database, tenantId, quotationId, currentReference.Id, cancellationToken);

        if (current.Status is QuotationStatuses.Accepted or QuotationStatuses.Rejected or QuotationStatuses.Superseded)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation revision in {current.Status} cannot be revised.",
                new Dictionary<string, string> { ["status"] = current.Status });
        }

        var entity = await legalEntities.Get(quotation.LegalEntityId, cancellationToken);

        if (Format.BusinessDate(entity.TimeZone, now) > current.ValidityEndDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "An expired quotation cannot be revised.",
                new Dictionary<string, string> { ["validityEndDate"] = current.ValidityEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }
        var lines = await QuotationQueries.TrackedLinesAsync(database, tenantId, current.Id, cancellationToken);
        var nextNumber = (await database.QuotationRevisions
            .Where(x => x.TenantId == tenantId && x.QuotationId == quotationId)
            .MaxAsync(x => (int?)x.RevisionNumber, cancellationToken) ?? 0) + 1;
        var revisionId = Guid.NewGuid();
        var copied = lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new QuotationRevisionLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RevisionId = revisionId,
                LineNumber = line.LineNumber,
                ItemId = line.ItemId,
                Quantity = line.Quantity,
                Uom = line.Uom,
                UnitPrice = line.UnitPrice,
                PriceSource = line.PriceSource,
                PriceReferenceId = line.PriceReferenceId,
                PriceListCode = line.PriceListCode,
                PriceBreakMinimumQuantity = line.PriceBreakMinimumQuantity,
                DiscountPercent = line.DiscountPercent,
                AppliedMaxDiscountPercent = line.AppliedMaxDiscountPercent,
                DiscountOverrideActorId = line.DiscountOverrideActorId,
                DiscountOverrideReason = line.DiscountOverrideReason,
                Currency = line.Currency,
                LineAmount = line.LineAmount
            })
            .ToList();
        var revision = new QuotationRevision
        {
            Id = revisionId,
            TenantId = tenantId,
            QuotationId = quotationId,
            RevisionNumber = nextNumber,
            Version = 1,
            Status = QuotationStatuses.Draft,
            QuotationDate = current.QuotationDate,
            RequestedDeliveryDate = current.RequestedDeliveryDate,
            ValidityEndDate = current.ValidityEndDate,
            Currency = current.Currency,
            TotalAmount = current.TotalAmount,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        var previousQuotationVersion = quotation.Version;
        var superseded = current with
        {
            Status = QuotationStatuses.Superseded,
            Version = current.Version + 1,
            UpdatedAt = now
        };
        database.Entry(current).CurrentValues.SetValues(superseded);

        var updated = quotation with
        {
            CurrentRevisionId = revisionId,
            Status = QuotationStatuses.Draft,
            QuotationDate = current.QuotationDate,
            RequestedDeliveryDate = current.RequestedDeliveryDate,
            ValidityEndDate = current.ValidityEndDate,
            Currency = current.Currency,
            TotalAmount = current.TotalAmount,
            AcceptedAt = null,
            RejectedAt = null,
            RejectionReason = null,
            Version = quotation.Version + 1,
            UpdatedAt = now
        };
        database.Entry(quotation).CurrentValues.SetValues(updated);
        database.QuotationRevisions.Add(revision);
        database.QuotationRevisionLines.AddRange(copied);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "QuotationRevisionCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    revisionId,
                    revisionNumber = nextNumber,
                    previousRevisionId = current.Id,
                    lineCount = copied.Count,
                    totalAmount = revision.TotalAmount,
                    revision.Currency,
                    actorUserId = session.UserId
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "revision_created",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { currentRevisionId = current.Id, revisionNumber = current.RevisionNumber, version = previousQuotationVersion },
                new { currentRevisionId = revisionId, revisionNumber = nextNumber, version = updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Created(
            $"/api/v1/quotations/{quotationId}/revisions/{revisionId}",
            QuotationQueries.RevisionView(updated, revision, copied));
    }

    internal static async Task<IResult> ListRevisions(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");
        await scopeAuthorizer.Demand(SalesPermissions.Read, quotation.LegalEntityId, cancellationToken);
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.QuotationRevisions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.QuotationId == quotationId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var lineRows = rows.Count == 0
            ? []
            : await database.QuotationRevisionLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.RevisionId))
                .ToListAsync(cancellationToken);
        var byRevision = lineRows.GroupBy(x => x.RevisionId).ToDictionary(x => x.Key, x => x.ToList());
        var views = rows
            .Select(row => QuotationQueries.RevisionView(quotation, row, byRevision.GetValueOrDefault(row.Id, [])))
            .ToList();
        return Results.Ok(new PageView<QuotationRevisionView>(
            views,
            Paging.Meta(rows, hasMore, x => x.Id)));
    }

    internal static async Task<IResult> GetRevision(
        Guid quotationId,
        Guid revisionId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");
        await scopeAuthorizer.Demand(SalesPermissions.Read, quotation.LegalEntityId, cancellationToken);
        var revision = await QuotationQueries.FindRevisionAsync(database, tenantId, quotationId, revisionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
        var lines = await QuotationQueries.LinesAsync(database, tenantId, revisionId, cancellationToken);
        context.SetVersionHeader(revision.Version);
        return Results.Ok(QuotationQueries.RevisionView(quotation, revision, lines));
    }

    internal static async Task<IResult> UpdateRevision(
        Guid quotationId,
        Guid revisionId,
        UpdateQuotationRevisionRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        var revision = await QuotationQueries.LockRevisionAsync(database, tenantId, quotationId, revisionId, cancellationToken);

        if (quotation.CurrentRevisionId != revision.Id)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_REVISION_SUPERSEDED,
                "Only the current quotation revision can be edited.",
                new Dictionary<string, string> { ["currentRevisionId"] = quotation.CurrentRevisionId.ToString() });
        }

        if (revision.Status != QuotationStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation revision in {revision.Status} cannot be edited.",
                new Dictionary<string, string> { ["status"] = revision.Status });
        }

        request.RequireVersion(revision.Version);
        var quotationDate = Format.EnsureDate(body.QuotationDate, "quotationDate");
        var requestedDeliveryDate = Format.EnsureDate(body.RequestedDeliveryDate, "requestedDeliveryDate");
        var entity = await legalEntities.Get(quotation.LegalEntityId, cancellationToken);

        if (Format.BusinessDate(entity.TimeZone, now) > revision.ValidityEndDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "An expired quotation revision cannot be edited.",
                new Dictionary<string, string> { ["validityEndDate"] = revision.ValidityEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }
        var draft = await QuotationComposer.BuildAsync(
            tenantId,
            entity,
            quotation.CustomerId,
            quotationDate,
            requestedDeliveryDate,
            body.Lines,
            revision.Id,
            session.UserId,
            partners,
            customerCreditSettings,
            items,
            priceResolver,
            uomConverter,
            scopeAuthorizer,
            configuration,
            cancellationToken);
        var existingLines = await QuotationQueries.TrackedLinesAsync(database, tenantId, revision.Id, cancellationToken);
        database.QuotationRevisionLines.RemoveRange(existingLines);
        database.QuotationRevisionLines.AddRange(draft.Lines);
        var updatedRevision = revision with
        {
            Version = revision.Version + 1,
            QuotationDate = draft.QuotationDate,
            RequestedDeliveryDate = draft.RequestedDeliveryDate,
            ValidityEndDate = draft.ValidityEndDate,
            Currency = entity.BaseCurrency,
            TotalAmount = draft.TotalAmount,
            UpdatedAt = now
        };
        var updatedQuotation = quotation with
        {
            Version = quotation.Version + 1,
            QuotationDate = draft.QuotationDate,
            RequestedDeliveryDate = draft.RequestedDeliveryDate,
            ValidityEndDate = draft.ValidityEndDate,
            Currency = entity.BaseCurrency,
            TotalAmount = draft.TotalAmount,
            UpdatedAt = now
        };
        var previousQuotationVersion = quotation.Version;
        var previousRevisionTotalAmount = revision.TotalAmount;
        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(quotation).CurrentValues.SetValues(updatedQuotation);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "revision_updated",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { revisionId = revision.Id, revision.RevisionNumber, version = previousQuotationVersion, totalAmount = previousRevisionTotalAmount },
                new { revisionId = revision.Id, revision.RevisionNumber, version = updatedQuotation.Version, totalAmount = updatedRevision.TotalAmount }),
            cancellationToken);
        context.SetVersionHeader(updatedRevision.Version);
        return Results.Ok(QuotationQueries.RevisionView(updatedQuotation, updatedRevision, draft.Lines));
    }

    internal static async Task<IResult> IssueRevision(
        Guid quotationId,
        Guid revisionId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        var revision = await QuotationQueries.LockRevisionAsync(database, tenantId, quotationId, revisionId, cancellationToken);

        if (quotation.CurrentRevisionId != revision.Id)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_REVISION_SUPERSEDED,
                "Only the current quotation revision can be issued.",
                new Dictionary<string, string> { ["currentRevisionId"] = quotation.CurrentRevisionId.ToString() });
        }

        request.RequireVersion(revision.Version);
        var lines = await QuotationQueries.TrackedLinesAsync(database, tenantId, revision.Id, cancellationToken);

        if (revision.Status == QuotationStatuses.Confirmed)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(revision.Version);
            return Results.Ok(QuotationQueries.RevisionView(quotation, revision, lines));
        }

        if (revision.Status != QuotationStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation revision in {revision.Status} cannot be issued.",
                new Dictionary<string, string> { ["status"] = revision.Status });
        }

        if (revision.ValidityEndDate <= revision.QuotationDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "A quotation requires a non-zero validity period before it can be issued.",
                new Dictionary<string, string> { ["validityEndDate"] = revision.ValidityEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        if (lines.Count == 0 || lines.All(x => x.UnitPrice <= 0))
        {
            throw new Rejection(
                RejectionCodes.SALES_PRICE_NOT_FOUND,
                "A quotation requires at least one priced line before it can be issued.",
                new Dictionary<string, string> { ["lines"] = "At least one priced line." });
        }

        var previousStatus = revision.Status;
        var previousRevisionVersion = revision.Version;
        var previousQuotationVersion = quotation.Version;
        var updatedRevision = revision with { Version = revision.Version + 1, Status = QuotationStatuses.Confirmed, UpdatedAt = now };
        var updatedQuotation = quotation with { Version = quotation.Version + 1, Status = QuotationStatuses.Confirmed, UpdatedAt = now };
        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(quotation).CurrentValues.SetValues(updatedQuotation);
        AddIssuedEvent(database, tenantId, updatedQuotation, updatedRevision, lines, session.UserId, now, httpContextAccessor);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "issued",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = previousStatus, revisionId = revision.Id, version = previousRevisionVersion },
                new { status = updatedRevision.Status, revisionId = updatedRevision.Id, version = updatedRevision.Version }),
            cancellationToken);
        context.SetVersionHeader(updatedRevision.Version);
        return Results.Ok(QuotationQueries.RevisionView(updatedQuotation, updatedRevision, lines));
    }

    internal static async Task<IResult> AcceptRevision(
        Guid quotationId,
        Guid revisionId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        var revision = await QuotationQueries.LockRevisionAsync(database, tenantId, quotationId, revisionId, cancellationToken);
        EnsureCurrentRevision(quotation, revision, "accepted");
        request.RequireVersion(revision.Version);
        var entity = await legalEntities.Get(quotation.LegalEntityId, cancellationToken);
        return await AcceptCore(
            database,
            tenantId,
            quotation,
            revision,
            session.UserId,
            now,
            entity,
            auditTrail,
            httpContextAccessor,
            context,
            transaction,
            cancellationToken);
    }

    internal static async Task<IResult> RejectRevision(
        Guid quotationId,
        Guid revisionId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<RejectQuotationRequest>(request, cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        var revision = await QuotationQueries.LockRevisionAsync(database, tenantId, quotationId, revisionId, cancellationToken);
        EnsureCurrentRevision(quotation, revision, "rejected");
        request.RequireVersion(revision.Version);
        return await RejectCore(
            database,
            tenantId,
            quotation,
            revision,
            session.UserId,
            now,
            body?.Reason,
            auditTrail,
            httpContextAccessor,
            context,
            transaction,
            cancellationToken);
    }

    internal static async Task<IResult> IssueCurrent(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        request.RequireVersion(quotation.Version);
        EnsureRevisionHeader(quotation, request);
        var revision = await LockCurrentRevisionAsync(database, tenantId, quotation, cancellationToken);
        var lines = await QuotationQueries.TrackedLinesAsync(database, tenantId, revision.Id, cancellationToken);

        if (revision.Status == QuotationStatuses.Confirmed)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(quotation.Version);
            return Results.Ok(QuotationQueries.View(quotation, revision, lines));
        }

        if (revision.Status != QuotationStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {revision.Status} cannot be issued.",
                new Dictionary<string, string> { ["status"] = revision.Status });
        }

        if (revision.ValidityEndDate <= revision.QuotationDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "A quotation requires a non-zero validity period before it can be issued.",
                new Dictionary<string, string> { ["validityEndDate"] = revision.ValidityEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        if (lines.Count == 0 || lines.All(x => x.UnitPrice <= 0))
        {
            throw new Rejection(
                RejectionCodes.SALES_PRICE_NOT_FOUND,
                "A quotation requires at least one priced line before it can be issued.",
                new Dictionary<string, string> { ["lines"] = "At least one priced line." });
        }

        var previousStatus = revision.Status;
        var previousRevisionVersion = revision.Version;
        var previousQuotationVersion = quotation.Version;
        var updatedRevision = revision with { Version = revision.Version + 1, Status = QuotationStatuses.Confirmed, UpdatedAt = now };
        var updatedQuotation = quotation with { Version = quotation.Version + 1, Status = QuotationStatuses.Confirmed, UpdatedAt = now };
        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(quotation).CurrentValues.SetValues(updatedQuotation);
        AddIssuedEvent(database, tenantId, updatedQuotation, updatedRevision, lines, session.UserId, now, httpContextAccessor);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "issued",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = previousStatus, revisionId = revision.Id, version = previousQuotationVersion },
                new { status = updatedRevision.Status, revisionId = updatedRevision.Id, version = updatedRevision.Version }),
            cancellationToken);
        context.SetVersionHeader(updatedQuotation.Version);
        return Results.Ok(QuotationQueries.View(updatedQuotation, updatedRevision, lines));
    }

    internal static async Task<IResult> AcceptCurrent(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        request.RequireVersion(quotation.Version);
        EnsureRevisionHeader(quotation, request);
        var revision = await LockCurrentRevisionAsync(database, tenantId, quotation, cancellationToken);
        var lines = await QuotationQueries.TrackedLinesAsync(database, tenantId, revision.Id, cancellationToken);

        if (revision.Status == QuotationStatuses.Accepted)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(quotation.Version);
            return Results.Ok(QuotationQueries.View(quotation, revision, lines));
        }

        if (revision.Status != QuotationStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {revision.Status} cannot be accepted until it is issued.",
                new Dictionary<string, string> { ["status"] = revision.Status });
        }

        var entity = await legalEntities.Get(quotation.LegalEntityId, cancellationToken);

        if (Format.BusinessDate(entity.TimeZone, now) > revision.ValidityEndDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "The quotation passed its validity end date.",
                new Dictionary<string, string> { ["validityEndDate"] = revision.ValidityEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var previousStatus = revision.Status;
        var previousRevisionVersion = revision.Version;
        var previousQuotationVersion = quotation.Version;
        var updatedRevision = revision with { Version = revision.Version + 1, Status = QuotationStatuses.Accepted, AcceptedAt = now, UpdatedAt = now };
        var updatedQuotation = quotation with { Version = quotation.Version + 1, Status = QuotationStatuses.Accepted, AcceptedAt = now, UpdatedAt = now };
        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(quotation).CurrentValues.SetValues(updatedQuotation);
        AddAcceptedEvent(database, tenantId, updatedQuotation, updatedRevision, session.UserId, now, httpContextAccessor);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "accepted",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = previousStatus, revisionId = revision.Id, version = previousQuotationVersion },
                new { status = updatedRevision.Status, revisionId = updatedRevision.Id, version = updatedRevision.Version, acceptedAt = now }),
            cancellationToken);
        context.SetVersionHeader(updatedQuotation.Version);
        return Results.Ok(QuotationQueries.View(updatedQuotation, updatedRevision, lines));
    }

    internal static async Task<IResult> RejectCurrent(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<RejectQuotationRequest>(request, cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);
        request.RequireVersion(quotation.Version);
        EnsureRevisionHeader(quotation, request);
        var revision = await LockCurrentRevisionAsync(database, tenantId, quotation, cancellationToken);
        var lines = await QuotationQueries.TrackedLinesAsync(database, tenantId, revision.Id, cancellationToken);

        if (revision.Status == QuotationStatuses.Rejected)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(quotation.Version);
            return Results.Ok(QuotationQueries.View(quotation, revision, lines));
        }

        if (revision.Status != QuotationStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {revision.Status} cannot be rejected.",
                new Dictionary<string, string> { ["status"] = revision.Status });
        }

        var reason = Format.Text(body?.Reason, "reason", 500, false);
        var previousStatus = revision.Status;
        var previousRevisionVersion = revision.Version;
        var previousQuotationVersion = quotation.Version;
        var updatedRevision = revision with
        {
            Version = revision.Version + 1,
            Status = QuotationStatuses.Rejected,
            RejectionReason = reason.Length == 0 ? null : reason,
            RejectedAt = now,
            UpdatedAt = now
        };
        var updatedQuotation = quotation with
        {
            Version = quotation.Version + 1,
            Status = QuotationStatuses.Rejected,
            RejectionReason = reason.Length == 0 ? null : reason,
            RejectedAt = now,
            UpdatedAt = now
        };
        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(quotation).CurrentValues.SetValues(updatedQuotation);
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "QuotationRejected",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    revisionId = revision.Id,
                    revisionNumber = revision.RevisionNumber,
                    reason = updatedRevision.RejectionReason,
                    actorUserId = session.UserId,
                    rejectedAt = now
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "rejected",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = previousStatus, revisionId = revision.Id, version = previousQuotationVersion },
                new { status = updatedRevision.Status, revisionId = updatedRevision.Id, version = updatedRevision.Version, reason = updatedRevision.RejectionReason, rejectedAt = now }),
            cancellationToken);
        context.SetVersionHeader(updatedQuotation.Version);
        return Results.Ok(QuotationQueries.View(updatedQuotation, updatedRevision, lines));
    }

    private static async Task<QuotationRevision> LockCurrentRevisionAsync(
        SalesDbContext database,
        Guid tenantId,
        Quotation quotation,
        CancellationToken cancellationToken)
    {
        var reference = await QuotationQueries.CurrentRevisionAsync(database, tenantId, quotation, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
        return await QuotationQueries.LockRevisionAsync(database, tenantId, quotation.Id, reference.Id, cancellationToken);
    }

    private static async Task<IResult> AcceptCore(
        SalesDbContext database,
        Guid tenantId,
        Quotation quotation,
        QuotationRevision revision,
        Guid actorUserId,
        DateTimeOffset now,
        LegalEntitySnapshot entity,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        HttpContext context,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        var lines = await QuotationQueries.TrackedLinesAsync(database, tenantId, revision.Id, cancellationToken);

        if (revision.Status == QuotationStatuses.Accepted)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(revision.Version);
            return Results.Ok(QuotationQueries.RevisionView(quotation, revision, lines));
        }

        if (revision.Status != QuotationStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {revision.Status} cannot be accepted until it is issued.",
                new Dictionary<string, string> { ["status"] = revision.Status });
        }

        if (Format.BusinessDate(entity.TimeZone, now) > revision.ValidityEndDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "The quotation passed its validity end date.",
                new Dictionary<string, string> { ["validityEndDate"] = revision.ValidityEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var previousStatus = revision.Status;
        var previousRevisionVersion = revision.Version;
        var previousQuotationVersion = quotation.Version;
        var updatedRevision = revision with { Version = revision.Version + 1, Status = QuotationStatuses.Accepted, AcceptedAt = now, UpdatedAt = now };
        var updatedQuotation = quotation with { Version = quotation.Version + 1, Status = QuotationStatuses.Accepted, AcceptedAt = now, UpdatedAt = now };
        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(quotation).CurrentValues.SetValues(updatedQuotation);
        AddAcceptedEvent(database, tenantId, updatedQuotation, updatedRevision, actorUserId, now, httpContextAccessor);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "accepted",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = previousStatus, revisionId = revision.Id, version = previousRevisionVersion },
                new { status = updatedRevision.Status, revisionId = updatedRevision.Id, version = updatedRevision.Version, acceptedAt = now }),
            cancellationToken);
        context.SetVersionHeader(updatedRevision.Version);
        return Results.Ok(QuotationQueries.RevisionView(updatedQuotation, updatedRevision, lines));
    }

    private static async Task<IResult> RejectCore(
        SalesDbContext database,
        Guid tenantId,
        Quotation quotation,
        QuotationRevision revision,
        Guid actorUserId,
        DateTimeOffset now,
        string? rawReason,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        HttpContext context,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        var lines = await QuotationQueries.TrackedLinesAsync(database, tenantId, revision.Id, cancellationToken);

        if (revision.Status == QuotationStatuses.Rejected)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(revision.Version);
            return Results.Ok(QuotationQueries.RevisionView(quotation, revision, lines));
        }

        if (revision.Status != QuotationStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {revision.Status} cannot be rejected.",
                new Dictionary<string, string> { ["status"] = revision.Status });
        }

        var reason = Format.Text(rawReason, "reason", 500, false);
        var previousStatus = revision.Status;
        var previousRevisionVersion = revision.Version;
        var previousQuotationVersion = quotation.Version;
        var updatedRevision = revision with
        {
            Version = revision.Version + 1,
            Status = QuotationStatuses.Rejected,
            RejectionReason = reason.Length == 0 ? null : reason,
            RejectedAt = now,
            UpdatedAt = now
        };
        var updatedQuotation = quotation with
        {
            Version = quotation.Version + 1,
            Status = QuotationStatuses.Rejected,
            RejectionReason = reason.Length == 0 ? null : reason,
            RejectedAt = now,
            UpdatedAt = now
        };
        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(quotation).CurrentValues.SetValues(updatedQuotation);
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "QuotationRejected",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    revisionId = revision.Id,
                    revisionNumber = revision.RevisionNumber,
                    reason = updatedRevision.RejectionReason,
                    actorUserId,
                    rejectedAt = now
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "rejected",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = previousStatus, revisionId = revision.Id, version = previousRevisionVersion },
                new { status = updatedRevision.Status, revisionId = updatedRevision.Id, version = updatedRevision.Version, reason = updatedRevision.RejectionReason, rejectedAt = now }),
            cancellationToken);
        context.SetVersionHeader(updatedRevision.Version);
        return Results.Ok(QuotationQueries.RevisionView(updatedQuotation, updatedRevision, lines));
    }

    private static void EnsureCurrentRevision(Quotation quotation, QuotationRevision revision, string action)
    {
        if (quotation.CurrentRevisionId != revision.Id)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_REVISION_SUPERSEDED,
                $"Only the current quotation revision can be {action}.",
                new Dictionary<string, string> { ["currentRevisionId"] = quotation.CurrentRevisionId.ToString() });
        }
    }

    private static void EnsureRevisionHeader(Quotation quotation, HttpRequest request)
    {
        if (!request.Headers.TryGetValue(RevisionHeader, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        if (!Guid.TryParse(raw.ToString(), out var target) || target != quotation.CurrentRevisionId)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_REVISION_SUPERSEDED,
                "The requested quotation revision has been superseded.",
                new Dictionary<string, string> { ["currentRevisionId"] = quotation.CurrentRevisionId.ToString() });
        }
    }

    private static void AddIssuedEvent(
        SalesDbContext database,
        Guid tenantId,
        Quotation quotation,
        QuotationRevision revision,
        IReadOnlyList<QuotationRevisionLine> lines,
        Guid actorUserId,
        DateTimeOffset now,
        IHttpContextAccessor httpContextAccessor)
    {
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "QuotationIssued",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    revisionId = revision.Id,
                    revisionNumber = revision.RevisionNumber,
                    revision.ValidityEndDate,
                    revision.TotalAmount,
                    revision.Currency,
                    issuedAt = now,
                    actorUserId,
                    lines = lines.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.UnitPrice,
                        x.PriceSource,
                        x.PriceReferenceId,
                        x.PriceListCode,
                        x.PriceBreakMinimumQuantity,
                        x.DiscountPercent,
                        x.LineAmount
                    })
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));
    }

    private static void AddAcceptedEvent(
        SalesDbContext database,
        Guid tenantId,
        Quotation quotation,
        QuotationRevision revision,
        Guid actorUserId,
        DateTimeOffset now,
        IHttpContextAccessor httpContextAccessor)
    {
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "QuotationAccepted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    revisionId = revision.Id,
                    revisionNumber = revision.RevisionNumber,
                    revision.TotalAmount,
                    revision.Currency,
                    actorUserId,
                    acceptedAt = now
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));
    }
}
