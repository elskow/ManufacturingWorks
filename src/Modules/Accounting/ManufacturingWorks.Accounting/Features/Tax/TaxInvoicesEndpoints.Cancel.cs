using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class TaxInvoicesEndpoints
{
    internal static async Task<IResult> Cancel(
        Guid taxInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        TaxInvoiceCancelRequest? body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockTaxInvoiceAsync(database, tenantId, taxInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, invoice.LegalEntityId, cancellationToken);
        request.RequireVersion(invoice.Version);

        if (invoice.Status != TaxInvoiceStatuses.Issued)
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.StatusInvalid,
                "Only an issued tax invoice can be cancelled.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        var reason = RequireReason(body?.Reason);
        var updated = invoice with
        {
            Status = TaxInvoiceStatuses.Cancelled,
            CancellationReason = reason,
            CancelledAt = now,
            CancelledByUserId = session.UserId,
            Version = invoice.Version + 1,
        };

        database.Entry(invoice).CurrentValues.SetValues(updated);
        AddCancelledOutbox(database, updated, now, correlationId);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The tax invoice changed while the request was processed.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.tax_invoice.cancel",
                "TaxInvoice",
                updated.Id,
                updated.LegalEntityId,
                new { status = invoice.Status },
                new { updated.Status, updated.CancellationReason, updated.CancelledAt }),
            cancellationToken);

        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(await ViewAsync(database, updated, cancellationToken));
    }
}
