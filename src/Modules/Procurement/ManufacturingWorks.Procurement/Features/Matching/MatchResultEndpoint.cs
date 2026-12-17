using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Procurement;

internal static class MatchResultEndpoint
{
    internal static async Task<IResult> Handle(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IConfiguration configuration,
        System.Security.Claims.ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var order = await PurchaseOrderQueries.FindAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        var lines = await PurchaseOrderQueries.LinesAsync(database, tenantId, purchaseOrderId, cancellationToken);
        var tolerance = ProcurementSettings.MatchTolerancePercent(configuration);

        return Results.Ok(BuildView(order, lines, tolerance));
    }

    internal static async Task<IResult> Override(
        Guid purchaseOrderId,
        OverrideMatchResultRequest body,
        ProcurementDbContext database,
        IConfiguration configuration,
        IAuditTrail auditTrail,
        System.Security.Claims.ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (!session.Holds(ProcurementPermissions.MatchOverride)
            && !session.Holds(ProcurementPermissions.LegacyMatchOverride))
        {
            throw new Rejection(
                ProcurementRejections.MatchOverrideForbidden,
                "Clearing a three-way match exception requires the procurement.match.override permission.");
        }

        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "At least one match exception line is required.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        request.RequireVersion(order.Version);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var tolerance = ProcurementSettings.MatchTolerancePercent(configuration);
        var computations = Matching.Compute(lines, tolerance).ToDictionary(x => x.PurchaseOrderLineId);
        var tracked = lines.ToDictionary(x => x.Id);

        foreach (var edit in body.Lines)
        {
            if (!tracked.TryGetValue(edit.PurchaseOrderLineId, out var trackedLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = edit.PurchaseOrderLineId.ToString() });
            }

            var reason = Format.Text(
                edit.Reason,
                "reason",
                500,
                true,
                ProcurementRejections.MatchOverrideReasonRequired);

            var computation = computations[trackedLine.Id];

            if (computation.WithinTolerance)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A line that sits inside tolerance has no match exception to clear.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = trackedLine.Id.ToString() });
            }

            database.Entry(trackedLine).CurrentValues.SetValues(trackedLine with
            {
                MatchOverrideReason = reason,
                MatchOverrideActorUserId = session.UserId,
                MatchOverriddenAt = now,
            });
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "match_overridden",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { version = order.Version },
                new
                {
                    version = updatedOrder.Version,
                    overrides = body.Lines.Select(x => new { x.PurchaseOrderLineId, x.Reason }),
                }),
            cancellationToken);

        context.SetVersionHeader(updatedOrder.Version);

        var refreshedLines = await PurchaseOrderQueries.LinesAsync(database, tenantId, order.Id, cancellationToken);
        return Results.Ok(BuildView(updatedOrder, refreshedLines, tolerance));
    }

    internal static MatchResultView BuildView(
        PurchaseOrder order,
        IReadOnlyList<PurchaseOrderLine> lines,
        decimal tolerance)
    {
        var computations = Matching.Compute(lines, tolerance);
        var currency = order.Currency;

        var views = computations
            .Select(line => new MatchResultLineView(
                line.PurchaseOrderLineId,
                Matching.LineStatus(line),
                Format.Quantity(line.OrderedQuantity, line.Uom),
                Format.Quantity(line.ReceivedQuantity, line.Uom),
                Format.Quantity(line.InvoicedQuantity, line.Uom),
                Format.Quantity(line.QuantityVariance, line.Uom),
                Format.Money(line.PriceVariance, currency),
                Format.Money(line.AmountVariance, currency),
                line.WithinTolerance,
                line.OverrideReason,
                line.OverrideActorUserId,
                line.OverriddenAt))
            .ToList();

        return new MatchResultView(
            order.Id,
            null,
            Matching.Status(computations),
            DateTimeOffset.UtcNow,
            views);
    }
}
