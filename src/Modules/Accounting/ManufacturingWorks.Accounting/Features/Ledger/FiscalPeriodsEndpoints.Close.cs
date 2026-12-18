using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> Close(
        Guid fiscalPeriodId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        PeriodCloseService closeService,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var period = await LockPeriodAsync(database, tenantId, fiscalPeriodId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No fiscal period matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.PeriodClose, period.LegalEntityId, cancellationToken);

        request.RequireVersion(period.Version);

        if (period.Status == "closed")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_NOT_CLOSABLE,
                "The fiscal period is already closed.",
                new Dictionary<string, string> { ["status"] = period.Status });
        }

        var entity = await legalEntities.GetForTenant(tenantId, period.LegalEntityId, cancellationToken);
        var report = await closeService.ReconcileAsync(tenantId, entity, period, cancellationToken);
        var evaluation = closeService.BuildChecklist(period, report);

        await closeService.RecordControlDiscrepanciesAsync(
            period,
            evaluation,
            session.UserId,
            correlationId,
            now,
            cancellationToken);

        if (!evaluation.View.CanClose)
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_NOT_CLOSABLE,
                "The fiscal period has blocking close checklist items.",
                PeriodCloseService.CloseRejectionFields(evaluation));
        }

        var closed = period with
        {
            Status = "closed",
            ClosedAt = now,
            ClosedByUserId = session.UserId,
            Version = period.Version + 1,
        };

        database.Entry(period).CurrentValues.SetValues(closed);
        AddPeriodClosedOutbox(database, closed, session.UserId, now, correlationId);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The fiscal period changed while the request was processed.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.period.close",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                new { status = "open" },
                new { status = "closed", closedAt = now, closedBy = session.UserId }),
            cancellationToken);

        httpContext.SetVersionHeader(closed.Version);
        return Results.Ok(View(closed));
    }
}
