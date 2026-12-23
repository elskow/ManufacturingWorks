using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class ShipmentAccess
{
    internal static async Task DemandReadAsync(
        IScopeAuthorizer scopeAuthorizer,
        SessionIdentity session,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        session.Demand(SalesPermissions.Read);

        if (!await scopeAuthorizer.Allows(SalesPermissions.Read, legalEntityId, cancellationToken))
        {
            throw NotFound();
        }
    }

    internal static async Task DemandManageAsync(
        IScopeAuthorizer scopeAuthorizer,
        SessionIdentity session,
        Guid warehouseId,
        CancellationToken cancellationToken)
    {
        session.Demand(SalesPermissions.DeliveryManage);

        try
        {
            await scopeAuthorizer.DemandWarehouse(
                SalesPermissions.DeliveryManage,
                warehouseId,
                cancellationToken);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.PLATFORM_SCOPE_FORBIDDEN)
        {
            throw NotFound();
        }
    }

    internal static Rejection NotFound() =>
        new(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No shipment matches the identifier.");
}

internal static class ShipmentEndpoints
{
    private const string CreateOperation = "sales_shipment_create";

    internal static async Task<IResult> List(
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? deliveryRequestId,
        string? status,
        string? carrier,
        string? trackingNumber,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await ShipmentAccess.DemandReadAsync(scopeAuthorizer, session, entityId, cancellationToken);
        }
        else
        {
            session.Demand(SalesPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.Shipments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                SalesPermissions.Read,
                candidateEntityIds,
                cancellationToken);
            query = query.Where(x => allowedEntityIds.Contains(x.LegalEntityId));
        }

        if (deliveryRequestId is { } deliveryId)
        {
            query = query.Where(x => x.DeliveryRequestId == deliveryId);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (!ShipmentStatuses.IsValid(normalized))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a shipment status.",
                    new Dictionary<string, string>
                    {
                        ["status"] = "planned, in_transit, delivered, or cancelled.",
                    });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (!string.IsNullOrWhiteSpace(carrier))
        {
            var pattern = $"%{carrier.Trim()}%";
            query = query.Where(x => EF.Functions.ILike(x.Carrier, pattern));
        }

        if (!string.IsNullOrWhiteSpace(trackingNumber))
        {
            var pattern = $"%{trackingNumber.Trim()}%";
            query = query.Where(x => x.TrackingNumber != null && EF.Functions.ILike(x.TrackingNumber, pattern));
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var views = await ShipmentQueries.ViewsAsync(
            database,
            tenantId,
            rows,
            includeEvents: false,
            cancellationToken);

        return Results.Ok(new PageView<ShipmentView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Get(
        Guid shipmentId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var shipment = await ShipmentQueries.FindAsync(database, tenantId, shipmentId, cancellationToken)
            ?? throw ShipmentAccess.NotFound();

        await ShipmentAccess.DemandReadAsync(scopeAuthorizer, session, shipment.LegalEntityId, cancellationToken);

        var view = await ShipmentQueries.ViewAsync(
            database,
            tenantId,
            shipment,
            includeEvents: true,
            cancellationToken);
        context.SetVersionHeader(shipment.Version);
        return Results.Ok(view);
    }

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
                new Dictionary<string, string> { ["body"] = "Required." });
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
            estimatedDeliveryAt,
        });
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == CreateOperation && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            if (!string.Equals(replay.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.SALES_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key was used for another shipment request.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Use a new key for another payload." });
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
                    new Dictionary<string, string> { ["status"] = delivery.Status });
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
                        ["status"] = activeShipment.Status,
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
            database.IdempotencyKeys.Add(new IdempotencyKey
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Operation = CreateOperation,
                Key = idempotencyKey,
                ResourceId = shipment.Id,
                RequestFingerprint = fingerprint,
                CreatedAt = now,
            });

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
                        new Dictionary<string, string> { ["trackingNumber"] = "Unique per carrier." });
                }

                if (string.Equals(constraint, "ux_shipments_active_delivery", StringComparison.Ordinal))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_SHIPMENT_DUPLICATE,
                        "An active shipment already exists for the delivery.",
                        new Dictionary<string, string> { ["deliveryRequestId"] = deliveryRequestId.ToString() });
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
                    shipment.Status,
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
                new Dictionary<string, string> { ["body"] = "Required." });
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
                new Dictionary<string, string> { ["status"] = shipment.Status });
        }

        if (shipment.Status is not (ShipmentStatuses.Planned or ShipmentStatuses.InTransit))
        {
            throw new Rejection(
                RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                $"A shipment in {shipment.Status} cannot be updated.",
                new Dictionary<string, string> { ["status"] = shipment.Status });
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
            UpdatedAt = now,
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
                new Dictionary<string, string> { ["trackingNumber"] = "Unique per carrier." });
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
                    shipment.EstimatedDeliveryAt,
                },
                new
                {
                    updated.Carrier,
                    updated.TrackingNumber,
                    updated.EstimatedDeliveryAt,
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

    internal static async Task<IResult> Dispatch(
        Guid shipmentId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var snapshot = await ShipmentQueries.FindAsync(database, tenantId, shipmentId, cancellationToken)
            ?? throw ShipmentAccess.NotFound();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var delivery = await DeliveryRequestQueries.LockAsync(
            database,
            tenantId,
            snapshot.DeliveryRequestId,
            cancellationToken);
        var shipment = await ShipmentQueries.LockAsync(database, tenantId, shipmentId, cancellationToken);
        await ShipmentAccess.DemandManageAsync(scopeAuthorizer, session, shipment.WarehouseId, cancellationToken);
        request.RequireVersion(shipment.Version);

        if (ShipmentStatuses.IsTerminal(shipment.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_SHIPMENT_TERMINAL,
                $"A shipment in {shipment.Status} is terminal.",
                new Dictionary<string, string> { ["status"] = shipment.Status });
        }

        if (shipment.Status != ShipmentStatuses.Planned)
        {
            throw new Rejection(
                RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                $"A shipment in {shipment.Status} cannot be dispatched.",
                new Dictionary<string, string> { ["status"] = shipment.Status });
        }

        if (delivery.StockPostingId is null || !DeliveryRequestStatuses.IsIssued(delivery.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_NOT_CONFIRMED,
                "The delivery must be confirmed and goods issued before the shipment can be dispatched.",
                new Dictionary<string, string>
                {
                    ["status"] = delivery.Status,
                    ["stockPostingId"] = delivery.StockPostingId?.ToString() ?? "",
                });
        }

        var carrier = Format.Text(
            shipment.Carrier,
            "carrier",
            128,
            true,
            RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID);
        var trackingText = Format.Text(
            shipment.TrackingNumber,
            "trackingNumber",
            128,
            false,
            RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID);
        var order = await database.SalesOrders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == delivery.SalesOrderId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No sales order matches the delivery.");
        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            delivery.Id,
            cancellationToken);

        await ShipmentWorkflow.SyncPackagesAsync(
            database,
            tenantId,
            shipment.Id,
            delivery.Id,
            now,
            cancellationToken);
        var goodsIssueAt = delivery.GoodsIssueAt ?? now;
        var goodsIssueDate = delivery.GoodsIssueDate ?? DateOnly.FromDateTime(goodsIssueAt.UtcDateTime);
        var updated = ShipmentWorkflow.MarkInTransit(database, shipment, goodsIssueAt, now);
        ShipmentWorkflow.AddStatusChangedEvent(
            database,
            tenantId,
            updated,
            ShipmentStatuses.Planned,
            delivery,
            session.UserId,
            now,
            correlationId);
        ShipmentWorkflow.AddDispatchedEvent(
            database,
            tenantId,
            updated,
            delivery,
            order,
            deliveryLines,
            delivery.StockPostingId.Value,
            delivery.StockPostingNumber ?? "",
            goodsIssueAt,
            goodsIssueDate,
            now,
            correlationId);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "dispatched",
                "Shipment",
                shipment.Id,
                shipment.LegalEntityId,
                new { status = shipment.Status, shipment.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    updated.ShippedAt,
                    carrier,
                    trackingNumber = trackingText.Length == 0 ? null : trackingText,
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

    internal static async Task<IResult> Deliver(
        Guid shipmentId,
        RecordProofOfDeliveryRequest? body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var proofValues = ParseProof(body);
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        Shipment shipment;
        Shipment updated;
        ProofOfDelivery proof;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            shipment = await ShipmentQueries.LockAsync(database, tenantId, shipmentId, cancellationToken);
            await ShipmentAccess.DemandManageAsync(scopeAuthorizer, session, shipment.WarehouseId, cancellationToken);
            request.RequireVersion(shipment.Version);

            if (ShipmentStatuses.IsTerminal(shipment.Status))
            {
                if (shipment.Status == ShipmentStatuses.Delivered)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_PROOF_OF_DELIVERY_EXISTS,
                        "A proof of delivery already exists for the shipment.",
                        new Dictionary<string, string> { ["shipmentId"] = shipment.Id.ToString() });
                }

                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TERMINAL,
                    $"A shipment in {shipment.Status} is terminal.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (shipment.Status != ShipmentStatuses.InTransit)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                    $"A shipment in {shipment.Status} cannot record proof of delivery.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (shipment.ShippedAt is not { } shippedAt)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                    "The shipment has no dispatch timestamp.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (proofValues.ReceivedAt < shippedAt)
            {
                throw new Rejection(
                    RejectionCodes.SALES_PROOF_OF_DELIVERY_INVALID,
                    "The proof of delivery timestamp precedes the shipment dispatch timestamp.",
                    new Dictionary<string, string>
                    {
                        ["receivedAt"] = proofValues.ReceivedAt.ToString("O"),
                        ["shippedAt"] = shippedAt.ToString("O"),
                    });
            }

            var existingProof = await database.ProofsOfDelivery
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId && x.ShipmentId == shipment.Id,
                    cancellationToken);

            if (existingProof)
            {
                throw new Rejection(
                    RejectionCodes.SALES_PROOF_OF_DELIVERY_EXISTS,
                    "A proof of delivery already exists for the shipment.",
                    new Dictionary<string, string> { ["shipmentId"] = shipment.Id.ToString() });
            }

            var delivery = await DeliveryRequestQueries.FindAsync(
                database,
                tenantId,
                shipment.DeliveryRequestId,
                cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No delivery request matches the shipment.");
            var order = await database.SalesOrders
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == delivery.SalesOrderId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No sales order matches the delivery.");

            proof = new ProofOfDelivery
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Version = 1,
                ShipmentId = shipment.Id,
                RecipientName = proofValues.RecipientName,
                ReceivedAt = proofValues.ReceivedAt,
                SignatureText = proofValues.SignatureText,
                Note = proofValues.Note,
                PhotoReference = proofValues.PhotoReference,
                DocumentReference = proofValues.DocumentReference,
                RecordedBy = session.UserId,
                CreatedAt = now,
                UpdatedAt = now,
            };
            database.ProofsOfDelivery.Add(proof);
            updated = ShipmentWorkflow.MarkDelivered(database, shipment, proofValues.ReceivedAt, now);
            ShipmentWorkflow.AddDeliveredEvents(
                database,
                tenantId,
                updated,
                ShipmentStatuses.InTransit,
                proof,
                delivery,
                order,
                session.UserId,
                now,
                correlationId);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception)
                && string.Equals(
                    DatabaseErrors.UniqueViolationConstraint(exception),
                    "ux_proofs_of_delivery_shipment",
                    StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.SALES_PROOF_OF_DELIVERY_EXISTS,
                    "A proof of delivery already exists for the shipment.",
                    new Dictionary<string, string> { ["shipmentId"] = shipment.Id.ToString() });
            }
        }

        await auditTrail.Append(
            new AuditEntry(
                "delivered",
                "Shipment",
                shipment.Id,
                shipment.LegalEntityId,
                new { status = shipment.Status, shipment.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    updated.DeliveredAt,
                    proof.RecipientName,
                    proof.ReceivedAt,
                }),
            cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "recorded",
                "ProofOfDelivery",
                proof.Id,
                shipment.LegalEntityId,
                null,
                new
                {
                    proof.ShipmentId,
                    proof.RecipientName,
                    proof.ReceivedAt,
                    proof.Version,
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

    internal static async Task<IResult> UpdateProofOfDelivery(
        Guid shipmentId,
        RecordProofOfDeliveryRequest? body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var proofValues = ParseProof(body);
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        Shipment shipment;
        Shipment updated;
        ProofOfDelivery updatedProof;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            shipment = await ShipmentQueries.LockAsync(database, tenantId, shipmentId, cancellationToken);
            await ShipmentAccess.DemandManageAsync(scopeAuthorizer, session, shipment.WarehouseId, cancellationToken);
            request.RequireVersion(shipment.Version);

            if (shipment.Status == ShipmentStatuses.Cancelled)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TERMINAL,
                    "A cancelled shipment is terminal.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (shipment.Status != ShipmentStatuses.Delivered)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                    $"A shipment in {shipment.Status} cannot update proof of delivery.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (shipment.ShippedAt is { } shippedAt && proofValues.ReceivedAt < shippedAt)
            {
                throw new Rejection(
                    RejectionCodes.SALES_PROOF_OF_DELIVERY_INVALID,
                    "The proof of delivery timestamp precedes the shipment dispatch timestamp.",
                    new Dictionary<string, string>
                    {
                        ["receivedAt"] = proofValues.ReceivedAt.ToString("O"),
                        ["shippedAt"] = shippedAt.ToString("O"),
                    });
            }

            var proof = await database.ProofsOfDelivery
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.ShipmentId == shipment.Id,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No proof of delivery matches the shipment.");

            updatedProof = proof with
            {
                RecipientName = proofValues.RecipientName,
                ReceivedAt = proofValues.ReceivedAt,
                SignatureText = proofValues.SignatureText,
                Note = proofValues.Note,
                PhotoReference = proofValues.PhotoReference,
                DocumentReference = proofValues.DocumentReference,
                Version = proof.Version + 1,
                UpdatedAt = now,
            };
            database.Entry(proof).CurrentValues.SetValues(updatedProof);
            updated = shipment with
            {
                DeliveredAt = proofValues.ReceivedAt,
                Version = shipment.Version + 1,
                UpdatedAt = now,
            };
            database.Entry(shipment).CurrentValues.SetValues(updated);

            var delivery = await DeliveryRequestQueries.FindAsync(
                database,
                tenantId,
                shipment.DeliveryRequestId,
                cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No delivery request matches the shipment.");
            ShipmentWorkflow.AddProofOfDeliveryEvent(
                database,
                tenantId,
                updated,
                updatedProof,
                delivery,
                session.UserId,
                now,
                correlationId,
                "updated");

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "ProofOfDelivery",
                updatedProof.Id,
                shipment.LegalEntityId,
                new
                {
                    proofVersion = updatedProof.Version - 1,
                    deliveredAt = shipment.DeliveredAt,
                },
                new
                {
                    updatedProof.RecipientName,
                    updatedProof.ReceivedAt,
                    updatedProof.SignatureText,
                    updatedProof.Note,
                    updatedProof.PhotoReference,
                    updatedProof.DocumentReference,
                    proofVersion = updatedProof.Version,
                    updated.DeliveredAt,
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

    internal static async Task<IResult> RecordEvent(
        Guid shipmentId,
        RecordShipmentEventRequest? body,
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
                "A shipment event body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var status = Format.Text(body.Status, "status", 64, true);
        var locationText = Format.Text(body.Location, "location", 200, false);
        var descriptionText = Format.Text(body.Description, "description", 1000, false);
        var occurredAt = body.OccurredAt?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        Shipment updated;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            var shipment = await ShipmentQueries.LockAsync(database, tenantId, shipmentId, cancellationToken);
            await ShipmentAccess.DemandManageAsync(scopeAuthorizer, session, shipment.WarehouseId, cancellationToken);
            request.RequireVersion(shipment.Version);

            if (ShipmentStatuses.IsTerminal(shipment.Status))
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TERMINAL,
                    $"A shipment in {shipment.Status} is terminal and cannot receive tracking events.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (shipment.Status != ShipmentStatuses.InTransit)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                    $"A shipment in {shipment.Status} cannot receive tracking events before dispatch.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (shipment.ShippedAt is not { } shippedAt)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                    "The shipment has no dispatch timestamp.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (occurredAt < shippedAt)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_EVENT_TIMESTAMP_INVALID,
                    "A tracking event cannot predate the shipment dispatch timestamp.",
                    new Dictionary<string, string>
                    {
                        ["occurredAt"] = occurredAt.ToString("O"),
                        ["shippedAt"] = shippedAt.ToString("O"),
                    });
            }

            updated = shipment with
            {
                Version = shipment.Version + 1,
                UpdatedAt = now,
            };
            database.Entry(shipment).CurrentValues.SetValues(updated);
            database.ShipmentEvents.Add(new ShipmentEvent
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ShipmentId = shipment.Id,
                OccurredAt = occurredAt,
                Status = status,
                Location = locationText.Length == 0 ? null : locationText,
                Description = descriptionText.Length == 0 ? null : descriptionText,
                RecordedBy = session.UserId,
                ShipmentVersion = updated.Version,
                CreatedAt = now,
            });

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                "tracking_event",
                "Shipment",
                shipmentId,
                updated.LegalEntityId,
                new { shipmentVersion = updated.Version - 1 },
                new
                {
                    status,
                    occurredAt,
                    location = locationText.Length == 0 ? null : locationText,
                    description = descriptionText.Length == 0 ? null : descriptionText,
                    shipmentVersion = updated.Version,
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

    internal static async Task<IResult> Cancel(
        Guid shipmentId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<CancelShipmentRequest>(request, cancellationToken);
        var reasonText = Format.Text(body?.Reason, "reason", 500, false);
        var reason = reasonText.Length == 0 ? null : reasonText;
        Shipment updated;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            var shipment = await ShipmentQueries.LockAsync(database, tenantId, shipmentId, cancellationToken);
            await ShipmentAccess.DemandManageAsync(scopeAuthorizer, session, shipment.WarehouseId, cancellationToken);
            request.RequireVersion(shipment.Version);

            if (ShipmentStatuses.IsTerminal(shipment.Status))
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TERMINAL,
                    $"A shipment in {shipment.Status} is terminal and cannot be cancelled.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            if (shipment.Status != ShipmentStatuses.Planned)
            {
                throw new Rejection(
                    RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID,
                    $"A shipment in {shipment.Status} cannot be cancelled after dispatch.",
                    new Dictionary<string, string> { ["status"] = shipment.Status });
            }

            var delivery = await DeliveryRequestQueries.FindAsync(
                database,
                tenantId,
                shipment.DeliveryRequestId,
                cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No delivery request matches the shipment.");
            updated = ShipmentWorkflow.MarkCancelled(database, shipment, now);
            ShipmentWorkflow.AddStatusChangedEvent(
                database,
                tenantId,
                updated,
                ShipmentStatuses.Planned,
                delivery,
                session.UserId,
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext),
                reason);

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "Shipment",
                shipmentId,
                updated.LegalEntityId,
                new { status = ShipmentStatuses.Planned, version = updated.Version - 1 },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    reason,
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

    private sealed record ProofValues(
        string RecipientName,
        DateTimeOffset ReceivedAt,
        string? SignatureText,
        string? Note,
        string? PhotoReference,
        string? DocumentReference);

    private static ProofValues ParseProof(RecordProofOfDeliveryRequest? body)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A proof of delivery body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var recipientName = Format.Text(body.RecipientName, "recipientName", 200, true);

        if (body.ReceivedAt is not { } receivedAt || receivedAt == default)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "receivedAt is required.",
                new Dictionary<string, string> { ["receivedAt"] = "Required." });
        }

        var signatureText = Format.Text(body.SignatureText, "signatureText", 2000, false);
        var note = Format.Text(body.Note, "note", 1000, false);
        var photoReference = Format.Text(body.PhotoReference, "photoReference", 500, false);
        var documentReference = Format.Text(body.DocumentReference, "documentReference", 500, false);

        return new ProofValues(
            recipientName,
            receivedAt.ToUniversalTime(),
            signatureText.Length == 0 ? null : signatureText,
            note.Length == 0 ? null : note,
            photoReference.Length == 0 ? null : photoReference,
            documentReference.Length == 0 ? null : documentReference);
    }
}
