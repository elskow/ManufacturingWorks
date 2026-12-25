using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal sealed record ShipmentDispatchSync(
    Shipment Shipment,
    bool Created,
    bool Dispatched);

internal static class ShipmentWorkflow
{
    internal static async Task<Shipment> CreateAsync(
        SalesDbContext database,
        IDocumentNumbering numbering,
        Guid tenantId,
        Guid actorUserId,
        DeliveryRequest delivery,
        SalesOrder order,
        string carrier,
        string? trackingNumber,
        DateTimeOffset? estimatedDeliveryAt,
        string initialStatus,
        DateTimeOffset? shippedAt,
        DateTimeOffset now,
        string correlationId,
        bool emitCreatedEvent,
        CancellationToken cancellationToken)
    {
        await EnsureTrackingUniqueAsync(
            database,
            tenantId,
            carrier,
            trackingNumber,
            excludeShipmentId: null,
            cancellationToken);
        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "shipment", delivery.LegalEntityId),
            cancellationToken);
        var shipmentId = Guid.NewGuid();
        var shipment = new Shipment
        {
            Id = shipmentId,
            TenantId = tenantId,
            Version = 1,
            ShipmentNumber = allocated.Value,
            DeliveryRequestId = delivery.Id,
            LegalEntityId = delivery.LegalEntityId,
            WarehouseId = delivery.WarehouseId,
            Status = initialStatus,
            Carrier = carrier,
            TrackingNumber = trackingNumber,
            ShippedAt = shippedAt,
            EstimatedDeliveryAt = estimatedDeliveryAt,
            CreatedBy = actorUserId,
            CreatedAt = now,
            UpdatedAt = now
        };

        database.Shipments.Add(shipment);
        await SyncPackagesAsync(database, tenantId, shipmentId, delivery.Id, now, cancellationToken);

        if (emitCreatedEvent)
        {
            AddCreatedEvent(database, tenantId, shipment, delivery, order, actorUserId, now, correlationId);
        }

        return shipment;
    }

    internal static async Task SyncPackagesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid shipmentId,
        Guid deliveryRequestId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var packRecords = await database.PackRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.PackedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var existing = await database.ShipmentPackages
            .Where(x => x.TenantId == tenantId && x.ShipmentId == shipmentId)
            .ToListAsync(cancellationToken);
        var byPackRecord = existing.ToDictionary(x => x.PackRecordId);

        foreach (var pack in packRecords)
        {
            var current = byPackRecord.GetValueOrDefault(pack.Id);
            var snapshot = new ShipmentPackage
            {
                Id = current?.Id ?? Guid.NewGuid(),
                TenantId = tenantId,
                ShipmentId = shipmentId,
                PackRecordId = pack.Id,
                PackageNumber = pack.PackageNumber,
                PackageType = pack.PackageType,
                Quantity = pack.Quantity,
                GrossWeight = pack.GrossWeight,
                Dimensions = pack.Dimensions,
                CreatedAt = current?.CreatedAt ?? now
            };

            if (current is null)
            {
                database.ShipmentPackages.Add(snapshot);
            }
            else
            {
                database.Entry(current).CurrentValues.SetValues(snapshot);
            }
        }
    }

    internal static async Task EnsureTrackingUniqueAsync(
        SalesDbContext database,
        Guid tenantId,
        string carrier,
        string? trackingNumber,
        Guid? excludeShipmentId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(trackingNumber))
        {
            return;
        }

        var exists = await database.Shipments
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.Carrier == carrier
                    && x.TrackingNumber == trackingNumber
                    && x.Id != excludeShipmentId,
                cancellationToken);

        if (exists)
        {
            throw new Rejection(
                RejectionCodes.SALES_SHIPMENT_TRACKING_DUPLICATE,
                "The carrier tracking number is already used by another shipment.",
                new Dictionary<string, string> { ["trackingNumber"] = "Unique per carrier." });
        }
    }

    internal static Shipment MarkInTransit(
        SalesDbContext database,
        Shipment shipment,
        DateTimeOffset shippedAt,
        DateTimeOffset now)
    {
        var updated = shipment with
        {
            Status = ShipmentStatuses.InTransit,
            ShippedAt = shippedAt,
            Version = shipment.Version + 1,
            UpdatedAt = now
        };
        database.Entry(shipment).CurrentValues.SetValues(updated);
        return updated;
    }

    internal static Shipment MarkDelivered(
        SalesDbContext database,
        Shipment shipment,
        DateTimeOffset deliveredAt,
        DateTimeOffset now)
    {
        var updated = shipment with
        {
            Status = ShipmentStatuses.Delivered,
            DeliveredAt = deliveredAt,
            Version = shipment.Version + 1,
            UpdatedAt = now
        };
        database.Entry(shipment).CurrentValues.SetValues(updated);
        return updated;
    }

    internal static Shipment MarkCancelled(
        SalesDbContext database,
        Shipment shipment,
        DateTimeOffset now)
    {
        var updated = shipment with
        {
            Status = ShipmentStatuses.Cancelled,
            Version = shipment.Version + 1,
            UpdatedAt = now
        };
        database.Entry(shipment).CurrentValues.SetValues(updated);
        return updated;
    }

    internal static void AddCreatedEvent(
        SalesDbContext database,
        Guid tenantId,
        Shipment shipment,
        DeliveryRequest delivery,
        SalesOrder order,
        Guid actorUserId,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "ShipmentCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    shipmentId = shipment.Id,
                    shipmentNumber = shipment.ShipmentNumber,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    shipment.LegalEntityId,
                    customerId = order.CustomerId,
                    shipment.WarehouseId,
                    carrier = shipment.Carrier,
                    trackingNumber = shipment.TrackingNumber,
                    status = shipment.Status,
                    shippedAt = shipment.ShippedAt,
                    estimatedDeliveryAt = shipment.EstimatedDeliveryAt,
                    actorUserId,
                    version = shipment.Version
                },
                now,
                correlationId));
    }

    internal static void AddStatusChangedEvent(
        SalesDbContext database,
        Guid tenantId,
        Shipment shipment,
        string previousStatus,
        DeliveryRequest delivery,
        Guid actorUserId,
        DateTimeOffset now,
        string correlationId,
        string? reason = null)
    {
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "ShipmentStatusChanged",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    shipmentId = shipment.Id,
                    shipmentNumber = shipment.ShipmentNumber,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = delivery.SalesOrderId,
                    shipment.LegalEntityId,
                    previousStatus,
                    status = shipment.Status,
                    carrier = shipment.Carrier,
                    trackingNumber = shipment.TrackingNumber,
                    shippedAt = shipment.ShippedAt,
                    estimatedDeliveryAt = shipment.EstimatedDeliveryAt,
                    deliveredAt = shipment.DeliveredAt,
                    actorUserId,
                    reason,
                    version = shipment.Version
                },
                now,
                correlationId));
    }

    internal static void AddDispatchedEvent(
        SalesDbContext database,
        Guid tenantId,
        Shipment shipment,
        DeliveryRequest delivery,
        SalesOrder order,
        IReadOnlyList<DeliveryRequestLine> deliveryLines,
        Guid stockPostingId,
        string stockPostingNumber,
        DateTimeOffset goodsIssueAt,
        DateOnly goodsIssueDate,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "ShipmentDispatched",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    shipmentId = shipment.Id,
                    shipmentNumber = shipment.ShipmentNumber,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    shipment.LegalEntityId,
                    customerId = order.CustomerId,
                    delivery.WarehouseId,
                    carrier = shipment.Carrier,
                    trackingNumber = shipment.TrackingNumber,
                    shippingInstructions = delivery.ShippingInstructions,
                    specialHandling = delivery.SpecialHandling,
                    status = shipment.Status,
                    shippedAt = shipment.ShippedAt,
                    estimatedDeliveryAt = shipment.EstimatedDeliveryAt,
                    stockPostingId,
                    stockPostingNumber,
                    goodsIssueAt,
                    goodsIssueDate,
                    lines = deliveryLines.Select(line => new
                    {
                        deliveryRequestLineId = line.Id,
                        line.SalesOrderLineId,
                        line.ItemId,
                        line.DeliveredQuantity,
                        line.Uom
                    }),
                    version = shipment.Version
                },
                now,
                correlationId));
    }

    internal static void AddDeliveredEvents(
        SalesDbContext database,
        Guid tenantId,
        Shipment shipment,
        string previousStatus,
        ProofOfDelivery proof,
        DeliveryRequest delivery,
        SalesOrder order,
        Guid actorUserId,
        DateTimeOffset now,
        string correlationId)
    {
        if (previousStatus != shipment.Status)
        {
            AddStatusChangedEvent(
                database,
                tenantId,
                shipment,
                previousStatus,
                delivery,
                actorUserId,
                now,
                correlationId);
        }

        var deliveredEventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                deliveredEventId,
                "ShipmentDelivered",
                new
                {
                    eventId = deliveredEventId,
                    tenantId,
                    occurredAt = now,
                    shipmentId = shipment.Id,
                    shipmentNumber = shipment.ShipmentNumber,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    shipment.LegalEntityId,
                    customerId = order.CustomerId,
                    carrier = shipment.Carrier,
                    trackingNumber = shipment.TrackingNumber,
                    status = shipment.Status,
                    shippedAt = shipment.ShippedAt,
                    deliveredAt = shipment.DeliveredAt,
                    proofOfDeliveryId = proof.Id,
                    recipientName = proof.RecipientName,
                    receivedAt = proof.ReceivedAt,
                    recordedBy = actorUserId,
                    version = shipment.Version
                },
                now,
                correlationId));

        AddProofOfDeliveryEvent(
            database,
            tenantId,
            shipment,
            proof,
            delivery,
            actorUserId,
            now,
            correlationId,
            "created");
    }

    internal static void AddProofOfDeliveryEvent(
        SalesDbContext database,
        Guid tenantId,
        Shipment shipment,
        ProofOfDelivery proof,
        DeliveryRequest delivery,
        Guid actorUserId,
        DateTimeOffset now,
        string correlationId,
        string action)
    {
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "ProofOfDeliveryRecorded",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    action,
                    proofOfDeliveryId = proof.Id,
                    shipmentId = shipment.Id,
                    shipmentNumber = shipment.ShipmentNumber,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    shipment.LegalEntityId,
                    recipientName = proof.RecipientName,
                    receivedAt = proof.ReceivedAt,
                    signatureText = proof.SignatureText,
                    note = proof.Note,
                    photoReference = proof.PhotoReference,
                    documentReference = proof.DocumentReference,
                    recordedBy = proof.RecordedBy,
                    actorUserId,
                    proofVersion = proof.Version,
                    version = shipment.Version
                },
                now,
                correlationId));
    }

    internal static async Task<ShipmentDispatchSync?> SyncOnDeliveryPostAsync(
        SalesDbContext database,
        IDocumentNumbering numbering,
        Guid tenantId,
        Guid actorUserId,
        DeliveryRequest delivery,
        SalesOrder order,
        IReadOnlyList<DeliveryRequestLine> deliveryLines,
        Guid stockPostingId,
        string stockPostingNumber,
        DateTimeOffset goodsIssueAt,
        DateOnly goodsIssueDate,
        DateTimeOffset now,
        string correlationId,
        bool ship,
        CancellationToken cancellationToken)
    {
        var existing = await ShipmentQueries.LockActiveForDeliveryAsync(
            database,
            tenantId,
            delivery.Id,
            cancellationToken);

        if (existing is not null)
        {
            if (existing.Status != ShipmentStatuses.Planned)
            {
                return null;
            }

            var carrier = Format.Text(
                existing.Carrier,
                "carrier",
                128,
                true,
                RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID);
            await SyncPackagesAsync(database, tenantId, existing.Id, delivery.Id, now, cancellationToken);
            var updated = MarkInTransit(database, existing, goodsIssueAt, now);
            AddStatusChangedEvent(
                database,
                tenantId,
                updated,
                ShipmentStatuses.Planned,
                delivery,
                actorUserId,
                now,
                correlationId);
            AddDispatchedEvent(
                database,
                tenantId,
                updated,
                delivery,
                order,
                deliveryLines,
                stockPostingId,
                stockPostingNumber,
                goodsIssueAt,
                goodsIssueDate,
                now,
                correlationId);

            return new ShipmentDispatchSync(updated, Created: false, Dispatched: true);
        }

        if (!ship)
        {
            return null;
        }

        var deliveryCarrier = Format.Text(
            delivery.Carrier,
            "carrier",
            128,
            true,
            RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID);
        var trackingText = Format.Text(delivery.TrackingNumber, "trackingNumber", 128, false);
        var trackingNumber = trackingText.Length == 0 ? null : trackingText;
        var created = await CreateAsync(
            database,
            numbering,
            tenantId,
            actorUserId,
            delivery,
            order,
            deliveryCarrier,
            trackingNumber,
            estimatedDeliveryAt: null,
            ShipmentStatuses.InTransit,
            goodsIssueAt,
            now,
            correlationId,
            emitCreatedEvent: true,
            cancellationToken);
        AddDispatchedEvent(
            database,
            tenantId,
            created,
            delivery,
            order,
            deliveryLines,
            stockPostingId,
            stockPostingNumber,
            goodsIssueAt,
            goodsIssueDate,
            now,
            correlationId);

        return new ShipmentDispatchSync(created, Created: true, Dispatched: true);
    }

    internal static async Task<List<Shipment>> CancelPlannedForDeliveryAsync(
        SalesDbContext database,
        Guid tenantId,
        DeliveryRequest delivery,
        Guid actorUserId,
        string? reason,
        DateTimeOffset now,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var shipments = await ShipmentQueries.LockForDeliveryAsync(
            database,
            tenantId,
            delivery.Id,
            cancellationToken);
        var blocking = shipments.FirstOrDefault(x =>
            x.Status is ShipmentStatuses.InTransit or ShipmentStatuses.Delivered);

        if (blocking is not null)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_POSTED,
                "A delivery with a dispatched or delivered shipment cannot be cancelled.",
                new Dictionary<string, string>
                {
                    ["status"] = blocking.Status,
                    ["shipmentId"] = blocking.Id.ToString()
                });
        }

        var cancelled = new List<Shipment>();

        foreach (var shipment in shipments.Where(x => x.Status == ShipmentStatuses.Planned))
        {
            var updated = MarkCancelled(database, shipment, now);
            AddStatusChangedEvent(
                database,
                tenantId,
                updated,
                ShipmentStatuses.Planned,
                delivery,
                actorUserId,
                now,
                correlationId,
                reason);
            cancelled.Add(updated);
        }

        return cancelled;
    }
}
