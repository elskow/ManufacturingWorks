using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class DeliveryInstructionsEndpoints
{
    internal static async Task<IResult> Update(
        Guid deliveryRequestId,
        UpdateDeliveryInstructionsRequest? body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A delivery instruction body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, deliveryRequestId, cancellationToken);

        await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, delivery.WarehouseId, cancellationToken);
        request.RequireVersion(delivery.Version);

        if (delivery.StockPostingId is not null || DeliveryRequestStatuses.IsIssued(delivery.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_POSTED,
                "A posted delivery cannot change shipping instructions.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        if (delivery.Status is not (DeliveryRequestStatuses.Open
            or DeliveryRequestStatuses.PackedReady
            or DeliveryRequestStatuses.Packed))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot change shipping instructions.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var instructions = Format.Text(body.ShippingInstructions, "shippingInstructions", 2000, false);
        var carrier = Format.Text(body.Carrier, "carrier", 128, false);
        var tracking = Format.Text(body.TrackingNumber, "trackingNumber", 128, false);
        var specialHandling = Format.Text(body.SpecialHandling, "specialHandling", 500, false);

        if (tracking.Length > 0 && carrier.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID,
                "A tracking number requires a carrier.",
                new Dictionary<string, string>
                {
                    ["trackingNumber"] = "Provide a carrier with a tracking number.",
                    ["carrier"] = "Required when a tracking number is present.",
                });
        }

        var updated = delivery with
        {
            ShippingInstructions = instructions.Length == 0 ? null : instructions,
            Carrier = carrier.Length == 0 ? null : carrier,
            TrackingNumber = tracking.Length == 0 ? null : tracking,
            SpecialHandling = specialHandling.Length == 0 ? null : specialHandling,
            Version = delivery.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(delivery).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "instructions_updated",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                new
                {
                    delivery.Carrier,
                    delivery.TrackingNumber,
                    delivery.ShippingInstructions,
                    delivery.SpecialHandling,
                },
                new
                {
                    updated.Carrier,
                    updated.TrackingNumber,
                    updated.ShippingInstructions,
                    updated.SpecialHandling,
                }),
            cancellationToken);

        var lines = await DeliveryRequestQueries.LinesAsync(database, tenantId, deliveryRequestId, cancellationToken);
        var progress = await DeliveryFulfillmentQueries.ProgressAsync(
            database,
            tenantId,
            [deliveryRequestId],
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(DeliveryRequestQueries.View(
            updated,
            lines,
            progress.GetValueOrDefault(deliveryRequestId)));
    }
}
