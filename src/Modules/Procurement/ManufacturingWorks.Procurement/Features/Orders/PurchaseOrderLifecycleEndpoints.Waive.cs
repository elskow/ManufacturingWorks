using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Waive(
        Guid purchaseOrderId,
        WaivePurchaseOrderRequest body,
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

        var reason = Format.Text(body.Reason, "reason", 500, true);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A waive requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderApprove, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status is not (PurchaseOrderStatuses.PartiallyReceived or PurchaseOrderStatuses.FullyReceived))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A purchase order in {order.Status} cannot waive a remaining quantity.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var tracked = lines.ToDictionary(x => x.Id);
        var current = lines.ToDictionary(x => x.Id);

        foreach (var edit in body.Lines)
        {
            if (!tracked.TryGetValue(edit.PurchaseOrderLineId, out var trackedLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = edit.PurchaseOrderLineId.ToString() });
            }

            var line = current[trackedLine.Id];
            var quantity = ProcurementFormat.ParseQuantity(edit.WaivedQuantity, "lines.waivedQuantity");

            if (!string.Equals(quantity.Uom, line.Uom, StringComparison.OrdinalIgnoreCase))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_UOM_MISMATCH,
                    $"The waived quantity is expressed in {quantity.Uom} but the purchase order line is in {line.Uom}.",
                    new Dictionary<string, string> { ["uom"] = line.Uom });
            }

            var remaining = PurchaseOrderQueries.Remaining(line);

            if (quantity.Value > remaining)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_WAIVE_EXCEEDS_REMAINING,
                    "The waived quantity exceeds the remaining quantity of the line.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderLineId"] = line.Id.ToString(),
                        ["remaining"] = remaining.ToString("0.000000"),
                    });
            }

            var updatedLine = line with
            {
                WaivedQuantity = Amounts.RoundQuantity(line.WaivedQuantity + quantity.Value),
                WaivedAt = now,
            };

            database.Entry(trackedLine).CurrentValues.SetValues(updatedLine);
            current[trackedLine.Id] = updatedLine;
        }

        var updated = order with
        {
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        database.ApprovalActions.Add(new ApprovalAction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = order.LegalEntityId,
            EntityType = "PurchaseOrder",
            EntityId = order.Id,
            EntityVersion = updated.Version,
            Action = "waived",
            ActorUserId = session.UserId,
            Reason = reason,
            ApprovalInstanceId = order.ApprovalInstanceId,
            CreatedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "waived",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { version = order.Version },
                new { version = updated.Version, reason }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
