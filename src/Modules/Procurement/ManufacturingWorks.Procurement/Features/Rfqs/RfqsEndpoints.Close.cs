using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;
internal static partial class RfqsEndpoints
{
    internal static async Task<IResult> Close(
        Guid rfqId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var rfq = await RfqQueries.LockAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No RFQ matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, rfq.LegalEntityId, cancellationToken);

        request.RequireVersion(rfq.Version);

        if (string.Equals(rfq.Status, RfqStatuses.Issued, StringComparison.Ordinal))
        {
            var updated = rfq with
            {
                Version = rfq.Version + 1,
                Status = RfqStatuses.Closed,
                UpdatedAt = now,
            };

            database.Entry(rfq).CurrentValues.SetValues(updated);

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            await auditTrail.Append(
                new AuditEntry(
                    "closed",
                    "Rfq",
                    rfq.Id,
                    rfq.LegalEntityId,
                    new { status = rfq.Status },
                    new { status = updated.Status }),
                cancellationToken);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
        }

        var current = await RfqQueries.FindAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No RFQ matches the identifier.");

        context.SetVersionHeader(current.Version);
        return Results.Ok(await RfqQueries.ViewAsync(database, tenantId, rfqId, cancellationToken));
    }
}
