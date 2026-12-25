using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static partial class ShipmentEndpoints
{
    internal static async Task<IResult> Create(
        Guid deliveryRequestId,
        CreateShipmentRequest? body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A shipment body is required.",
                "body",
                "Required.");
        }

        var carrier = Format.Text(body.Carrier, "carrier", 128, true);
        var trackingText = Format.Text(body.TrackingNumber, "trackingNumber", 128, false);
        var trackingNumber = trackingText.Length == 0 ? null : trackingText;
        var estimatedDeliveryAt = body.EstimatedDeliveryAt?.ToUniversalTime();
        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = SalesRequest.Fingerprint(new
        {
            deliveryRequestId,
            carrier,
            trackingNumber,
            estimatedDeliveryAt
        });
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        var replay = await SalesIdempotency.FindAsync(
            database,
            tenantId,
            CreateOperation,
            idempotencyKey,
            cancellationToken);

        if (replay is not null)
        {
            if (!string.Equals(replay.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.SALES_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key was used for another shipment request.",
                    "Idempotency-Key",
                    "Use a new key for another payload.");
            }

            var replayed = await ShipmentQueries.FindAsync(database, tenantId, replay.ResourceId, cancellationToken)
                ?? throw ShipmentAccess.NotFound();
            await ShipmentAccess.DemandManageAsync(
                scopeAuthorizer,
                session,
                replayed.WarehouseId,
                cancellationToken);
            context.SetVersionHeader(replayed.Version);
            return Results.Ok(await ShipmentQueries.ViewAsync(
                database,
                tenantId,
                replayed,
                includeEvents: true,
                cancellationToken));
        }

        Shipment shipment;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            var delivery = await DeliveryRequestQueries.LockAsync(
                database,
                tenantId,
                deliveryRequestId,
                cancellationToken);
            await ShipmentAccess.DemandManageAsync(
                scopeAuthorizer,
                session,
                delivery.WarehouseId,
                cancellationToken);
            request.RequireVersion(delivery.Version);

            if (delivery.Status == DeliveryRequestStatuses.Cancelled)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                    "A cancelled delivery cannot open a shipment.",
                    "status",
                    delivery.Status);
            }

            var activeShipment = await database.Shipments
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.DeliveryRequestId == delivery.Id
                    && x.Status != ShipmentStatuses.Cancelled)
                .Select(x => new { x.Id, x.ShipmentNumber, x.Status })
                .FirstOrDefaultAsync(cancellationToken);

            if (activeShipment is not null)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_DUPLICATE,
                    "An active shipment already exists for the delivery.",
                    new Dictionary<string, string>
                    {
                        ["shipmentId"] = activeShipment.Id.ToString(),
                        ["shipmentNumber"] = activeShipment.ShipmentNumber,
                        ["status"] = activeShipment.Status
                    });
            }

            var order = await database.SalesOrders
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == delivery.SalesOrderId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No sales order matches the delivery.");

            shipment = await ShipmentWorkflow.CreateAsync(
                database,
                numbering,
                tenantId,
                session.UserId,
                delivery,
                order,
                carrier,
                trackingNumber,
                estimatedDeliveryAt,
                ShipmentStatuses.Planned,
                shippedAt: null,
                now,
                correlationId,
                emitCreatedEvent: true,
                cancellationToken);
            SalesIdempotency.Record(
                database,
                tenantId,
                CreateOperation,
                idempotencyKey,
                shipment.Id,
                fingerprint,
                now);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                var constraint = DatabaseErrors.UniqueViolationConstraint(exception);

                if (string.Equals(constraint, "ux_shipments_tracking", StringComparison.Ordinal))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_SHIPMENT_TRACKING_DUPLICATE,
                        "The carrier tracking number is already used by another shipment.",
                        "trackingNumber",
                        "Unique per carrier.");
                }

                if (string.Equals(constraint, "ux_shipments_active_delivery", StringComparison.Ordinal))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_SHIPMENT_DUPLICATE,
                        "An active shipment already exists for the delivery.",
                        "deliveryRequestId",
                        deliveryRequestId.ToString());
                }

                throw;
            }
        }

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "Shipment",
                shipment.Id,
                shipment.LegalEntityId,
                null,
                new
                {
                    shipment.ShipmentNumber,
                    shipment.DeliveryRequestId,
                    shipment.Carrier,
                    shipment.TrackingNumber,
                    shipment.Status
                }),
            cancellationToken);

        var view = await ShipmentQueries.ViewAsync(
            database,
            tenantId,
            shipment,
            includeEvents: true,
            cancellationToken);
        context.SetVersionHeader(shipment.Version);
        return Results.Created($"/api/v1/shipments/{shipment.Id}", view);
    }

    internal static async Task<IResult> Update(
        Guid shipmentId,
        UpdateShipmentRequest? body,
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
                "A shipment update body is required.",
                "body",
                "Required.");
        }

        var carrier = Format.Text(body.Carrier, "carrier", 128, true);
        var trackingText = Format.Text(body.TrackingNumber, "trackingNumber", 128, false);
        var trackingNumber = trackingText.Length == 0 ? null : trackingText;
        var estimatedDeliveryAt = body.EstimatedDeliveryAt?.ToUniversalTime();
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var shipment = await ShipmentQueries.LockAsync(database, tenantId, shipmentId, cancellationToken);
        await ShipmentAccess.DemandManageAsync(scopeAuthorizer, session, shipment.WarehouseId, cancellationToken);
        request.RequireVersion(shipment.Version);

        if (ShipmentStatuses.IsTerminal(shipment.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_SHIPMENT_TERMINAL,
                $"A shipment in {shipment.Status} is terminal and cannot be updated.",
                "status",
                shipment.Status);
        }

        if (shipment.Status is not (ShipmentStatuses.Planned or ShipmentStatuses.InTransit))
        {
            throw new Rejection(
                RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                $"A shipment in {shipment.Status} cannot be updated.",
                "status",
                shipment.Status);
        }

        await ShipmentWorkflow.EnsureTrackingUniqueAsync(
            database,
            tenantId,
            carrier,
            trackingNumber,
            shipment.Id,
            cancellationToken);
        var updated = shipment with
        {
            Carrier = carrier,
            TrackingNumber = trackingNumber,
            EstimatedDeliveryAt = estimatedDeliveryAt,
            Version = shipment.Version + 1,
            UpdatedAt = now
        };
        database.Entry(shipment).CurrentValues.SetValues(updated);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception)
            && string.Equals(
                DatabaseErrors.UniqueViolationConstraint(exception),
                "ux_shipments_tracking",
                StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.SALES_SHIPMENT_TRACKING_DUPLICATE,
                "The carrier tracking number is already used by another shipment.",
                "trackingNumber",
                "Unique per carrier.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "Shipment",
                shipment.Id,
                shipment.LegalEntityId,
                new
                {
                    shipment.Carrier,
                    shipment.TrackingNumber,
                    shipment.EstimatedDeliveryAt
                },
                new
                {
                    updated.Carrier,
                    updated.TrackingNumber,
                    updated.EstimatedDeliveryAt
                }),
            cancellationToken);

        var view = await ShipmentQueries.ViewAsync(
            database,
            tenantId,
            updated,
            includeEvents: true,
            cancellationToken);
        context.SetVersionHeader(updated.Version);
        return Results.Ok(view);
    }
}
