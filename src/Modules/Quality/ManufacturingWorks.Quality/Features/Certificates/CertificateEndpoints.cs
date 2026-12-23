using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

internal static class CertificateEndpoints
{
    internal static async Task<IResult> Create(
        Guid inspectionId,
        CreateCertificateRequest? body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        ITrackingDirectory tracking,
        ILotContextReader lotContexts,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var inspection = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        await scopeAuthorizer.Demand(
            QualityPermissions.CertificateIssue,
            inspection.LegalEntityId,
            cancellationToken);

        var lotId = CertificateSupport.EffectiveLot(inspection, body?.LotId);

        var existing = await database.CertificatesOfAnalysis
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.InspectionId == inspection.Id
                    && x.LotId == lotId
                    && x.Status != CertificateStatuses.Voided,
                cancellationToken);

        if (existing is not null)
        {
            throw ActiveCertificateExists(inspection.Id, lotId, existing.Id);
        }

        var snapshot = await CertificateSupport.SnapshotAsync(
            database,
            items,
            legalEntities,
            tracking,
            lotContexts,
            tenantId,
            inspection,
            lotId,
            cancellationToken);

        var certificate = new CertificateOfAnalysis
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = inspection.LegalEntityId,
            Number = null,
            InspectionId = inspection.Id,
            LotId = lotId,
            ItemId = inspection.ItemId,
            Status = CertificateStatuses.Draft,
            SnapshotJson = CertificateSnapshots.Serialize(snapshot),
            Version = 1,
            CreatedAt = now,
        };

        database.CertificatesOfAnalysis.Add(certificate);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();
            throw ActiveCertificateExists(inspection.Id, lotId, null);
        }

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "CertificateOfAnalysis",
                certificate.Id,
                certificate.LegalEntityId,
                null,
                new
                {
                    certificate.InspectionId,
                    certificate.LotId,
                    certificate.ItemId,
                    certificate.Status,
                    certificate.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(certificate.Version);
        return Results.Created(
            $"/api/v1/quality/certificates/{certificate.Id}",
            CertificateViews.View(certificate));
    }

    internal static async Task<IResult> Issue(
        Guid certificateId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        ITrackingDirectory tracking,
        ILotContextReader lotContexts,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var certificate = await CertificateViews.LockAsync(database, tenantId, certificateId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No certificate of analysis matches the identifier.");

        await scopeAuthorizer.Demand(
            QualityPermissions.CertificateIssue,
            certificate.LegalEntityId,
            cancellationToken);
        request.RequireVersion(certificate.Version);

        if (certificate.Status != CertificateStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CERTIFICATE_NOT_DRAFT,
                "Only a draft certificate of analysis can be issued.",
                new Dictionary<string, string> { ["status"] = certificate.Status });
        }

        var inspection = await InspectionViews.FindAsync(database, tenantId, certificate.InspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the certificate.");

        CertificateSupport.EffectiveLot(inspection, certificate.LotId);

        var snapshot = await CertificateSupport.SnapshotAsync(
            database,
            items,
            legalEntities,
            tracking,
            lotContexts,
            tenantId,
            inspection,
            certificate.LotId,
            cancellationToken);

        var number = (await numbering.Allocate(
            new DocumentNumberRequest(
                QualityNumbers.Module,
                QualityNumbers.CertificateOfAnalysis,
                certificate.LegalEntityId),
            cancellationToken)).Value;

        var priorStatus = certificate.Status;
        var priorVersion = certificate.Version;
        var updated = certificate with
        {
            Number = number,
            Status = CertificateStatuses.Issued,
            IssuedAt = now,
            IssuedByUserId = actorUserId,
            SnapshotJson = CertificateSnapshots.Serialize(snapshot),
            Version = certificate.Version + 1,
        };

        database.Entry(certificate).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CertificateOfAnalysisIssued",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    certificateId = updated.Id,
                    certificateNumber = updated.Number,
                    updated.Status,
                    updated.LegalEntityId,
                    updated.InspectionId,
                    inspectionNumber = snapshot.InspectionNumber,
                    updated.LotId,
                    lotCode = snapshot.LotCode,
                    updated.ItemId,
                    itemCode = snapshot.ItemCode,
                    updated.IssuedAt,
                    issuedBy = actorUserId,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The certificate number or scope changed concurrently.",
                new Dictionary<string, string> { ["certificateId"] = certificateId.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "issued",
                "CertificateOfAnalysis",
                updated.Id,
                updated.LegalEntityId,
                new { status = priorStatus, version = priorVersion },
                new
                {
                    status = updated.Status,
                    number = updated.Number,
                    issuedAt = now,
                    issuedBy = actorUserId,
                    version = updated.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(CertificateViews.View(updated));
    }

    internal static async Task<IResult> Void(
        Guid certificateId,
        VoidCertificateRequest? body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var certificate = await CertificateViews.LockAsync(database, tenantId, certificateId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No certificate of analysis matches the identifier.");

        await scopeAuthorizer.Demand(
            QualityPermissions.CertificateIssue,
            certificate.LegalEntityId,
            cancellationToken);
        request.RequireVersion(certificate.Version);

        if (certificate.Status == CertificateStatuses.Voided)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CERTIFICATE_ALREADY_VOIDED,
                "The certificate of analysis is already voided.",
                new Dictionary<string, string> { ["status"] = certificate.Status });
        }

        var reason = Format.Text(
            body?.Reason,
            "reason",
            512,
            true,
            RejectionCodes.QUALITY_CERTIFICATE_REASON_REQUIRED);

        var priorStatus = certificate.Status;
        var priorVersion = certificate.Version;
        var updated = certificate with
        {
            Status = CertificateStatuses.Voided,
            VoidedAt = now,
            VoidReason = reason,
            Version = certificate.Version + 1,
        };

        database.Entry(certificate).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "voided",
                "CertificateOfAnalysis",
                updated.Id,
                updated.LegalEntityId,
                new { status = priorStatus, version = priorVersion },
                new
                {
                    status = updated.Status,
                    voidReason = reason,
                    voidedAt = now,
                    voidedBy = actorUserId,
                    version = updated.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(CertificateViews.View(updated));
    }

    internal static async Task<IResult> List(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? inspectionId,
        Guid? lotId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } scopedLegalEntity)
        {
            await scopeAuthorizer.Demand(QualityPermissions.Read, scopedLegalEntity, cancellationToken);
        }
        else
        {
            session.Demand(QualityPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();
        var normalizedStatus = CertificateStatuses.EnsureFilter(status);
        var query = database.CertificatesOfAnalysis
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateIds = await query.Select(x => x.LegalEntityId).Distinct().ToListAsync(cancellationToken);
            var allowedIds = (await scopeAuthorizer.AllowedLegalEntityIds(
                QualityPermissions.Read,
                candidateIds,
                cancellationToken)).ToHashSet();
            query = query.Where(x => allowedIds.Contains(x.LegalEntityId));
        }

        if (inspectionId is { } inspection)
        {
            query = query.Where(x => x.InspectionId == inspection);
        }

        if (lotId is { } lot)
        {
            query = query.Where(x => x.LotId == lot);
        }

        if (normalizedStatus.Length > 0)
        {
            query = query.Where(x => x.Status == normalizedStatus);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<CertificateOfAnalysisView>(
            rows.Select(CertificateViews.View).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid certificateId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var certificate = await CertificateViews.FindAsync(database, session.RequiredTenantId, certificateId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No certificate of analysis matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, certificate.LegalEntityId, cancellationToken);
        context.SetVersionHeader(certificate.Version);
        return Results.Ok(CertificateViews.View(certificate));
    }

    internal static async Task<IResult> Document(
        Guid certificateId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IUserDirectory users,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var certificate = await CertificateViews.FindAsync(database, tenantId, certificateId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No certificate of analysis matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, certificate.LegalEntityId, cancellationToken);

        string? issuedBy = null;

        if (certificate.IssuedByUserId is { } issuerId)
        {
            var emails = await users.GetEmails(tenantId, [issuerId], cancellationToken);

            if (emails.TryGetValue(issuerId, out var email) && !string.IsNullOrWhiteSpace(email))
            {
                issuedBy = email;
            }
        }

        var snapshot = CertificateSnapshots.Deserialize(certificate.SnapshotJson)
            ?? new CertificateSnapshot("", "", "", null, "", [], []);
        var html = CertificateDocuments.Render(certificate, snapshot, issuedBy);

        return Results.Text(html, "text/html; charset=utf-8");
    }

    private static Rejection ActiveCertificateExists(Guid inspectionId, Guid lotId, Guid? existingId)
    {
        var fields = new Dictionary<string, string>
        {
            ["inspectionId"] = inspectionId.ToString(),
            ["lotId"] = lotId.ToString(),
        };

        if (existingId is { } id)
        {
            fields["certificateId"] = id.ToString();
        }

        return new Rejection(
            RejectionCodes.QUALITY_CERTIFICATE_ACTIVE_EXISTS,
            "An active certificate of analysis already exists for this inspection and lot.",
            fields);
    }
}
