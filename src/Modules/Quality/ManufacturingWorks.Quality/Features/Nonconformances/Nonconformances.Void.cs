using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class NonconformanceEndpoints
{
    internal static async Task<IResult> Void(
        Guid nonconformanceId,
        VoidNonconformanceRequest body,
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
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var nonconformance = await NonconformanceViews.LockAsync(database, tenantId, nonconformanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No nonconformance matches the identifier.");

        await scopeAuthorizer.Demand(
            QualityPermissions.NonconformanceRecord,
            nonconformance.LegalEntityId,
            cancellationToken);
        request.RequireVersion(nonconformance.Version);

        if (nonconformance.Status != QualityStatuses.NonconformanceOpen
            || nonconformance.VoidedAt is not null
            || nonconformance.VoidReason is not null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_NONCONFORMANCE_CLOSED,
                "Only an open nonconformance can be voided.",
                new Dictionary<string, string> { ["status"] = nonconformance.Status });
        }

        var reason = Format.Text(
            body.Reason,
            "reason",
            512,
            true,
            RejectionCodes.QUALITY_NONCONFORMANCE_CORRECTION_INVALID);

        var dispositions = await NonconformanceViews.DispositionsAsync(
            database,
            tenantId,
            [nonconformance.Id],
            cancellationToken);
        var priorStatus = nonconformance.Status;
        var priorVersion = nonconformance.Version;
        var updated = nonconformance with
        {
            Status = QualityStatuses.NonconformanceClosed,
            RemainingQuantity = 0m,
            ClosedAt = now,
            VoidReason = reason,
            VoidedAt = now,
            Version = nonconformance.Version + 1,
        };

        database.Entry(nonconformance).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "NonconformanceVoided",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    nonconformanceId = updated.Id,
                    updated.NonconformanceNumber,
                    updated.LegalEntityId,
                    updated.ItemId,
                    priorStatus,
                    updated.Status,
                    voidReason = reason,
                    voidedAt = now,
                    voidedBy = actorUserId,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "voided",
                "Nonconformance",
                updated.Id,
                updated.LegalEntityId,
                new { status = priorStatus, version = priorVersion },
                new
                {
                    status = updated.Status,
                    voidReason = reason,
                    voidedAt = now,
                    version = updated.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(NonconformanceViews.View(updated, dispositions));
    }
}
