using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class NonconformanceEndpoints
{
    internal static async Task<IResult> Update(
        Guid nonconformanceId,
        UpdateNonconformanceRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IPurchaseOrderReferenceReader purchaseOrders,
        IBusinessPartnerDirectory businessPartners,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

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
                "Only an open nonconformance can be updated.",
                new Dictionary<string, string> { ["status"] = nonconformance.Status });
        }

        var severity = body.Severity is null
            ? nonconformance.Severity
            : QualityNonconformanceSeverities.Ensure(body.Severity);
        var ownerId = body.OwnerId is null
            ? nonconformance.OwnerId
            : body.OwnerId == Guid.Empty
                ? null
                : body.OwnerId;
        var dueDate = body.DueDate is null
            ? nonconformance.DueDate
            : body.DueDate == default(DateOnly)
                ? null
                : body.DueDate;
        var containmentText = body.Containment is null
            ? nonconformance.Containment ?? ""
            : Format.Text(body.Containment, "containment", 1024, false);
        var containment = containmentText.Length == 0 ? null : containmentText;
        var attribution = await NonconformanceSupplierAttributionRules.ResolveUpdateAsync(
            tenantId,
            nonconformance.LegalEntityId,
            nonconformance,
            body.SupplierId,
            body.PurchaseOrderId,
            purchaseOrders,
            businessPartners,
            cancellationToken);

        var dispositions = await NonconformanceViews.DispositionsAsync(
            database,
            tenantId,
            [nonconformance.Id],
            cancellationToken);

        if (severity == nonconformance.Severity
            && ownerId == nonconformance.OwnerId
            && dueDate == nonconformance.DueDate
            && containment == nonconformance.Containment
            && attribution.SupplierId == nonconformance.SupplierId
            && attribution.PurchaseOrderId == nonconformance.PurchaseOrderId
            && attribution.PurchaseOrderNumber == nonconformance.PurchaseOrderNumber
            && attribution.SupplierCode == nonconformance.SupplierCode
            && attribution.SupplierName == nonconformance.SupplierName)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(nonconformance.Version);
            return Results.Ok(NonconformanceViews.View(nonconformance, dispositions));
        }

        var priorVersion = nonconformance.Version;
        var updated = nonconformance with
        {
            Severity = severity,
            OwnerId = ownerId,
            DueDate = dueDate,
            Containment = containment,
            SupplierId = attribution.SupplierId,
            PurchaseOrderId = attribution.PurchaseOrderId,
            PurchaseOrderNumber = attribution.PurchaseOrderNumber,
            SupplierCode = attribution.SupplierCode,
            SupplierName = attribution.SupplierName,
            Version = nonconformance.Version + 1,
        };

        database.Entry(nonconformance).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "Nonconformance",
                nonconformance.Id,
                nonconformance.LegalEntityId,
                new
                {
                    nonconformance.Severity,
                    nonconformance.OwnerId,
                    nonconformance.DueDate,
                    nonconformance.Containment,
                    nonconformance.SupplierId,
                    nonconformance.SupplierCode,
                    nonconformance.SupplierName,
                    nonconformance.PurchaseOrderId,
                    nonconformance.PurchaseOrderNumber,
                    version = priorVersion,
                },
                new
                {
                    updated.Severity,
                    updated.OwnerId,
                    updated.DueDate,
                    updated.Containment,
                    updated.SupplierId,
                    updated.SupplierCode,
                    updated.SupplierName,
                    updated.PurchaseOrderId,
                    updated.PurchaseOrderNumber,
                    version = updated.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(NonconformanceViews.View(updated, dispositions));
    }
}
