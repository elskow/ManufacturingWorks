using System.Globalization;
using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static partial class DeliveryRequestsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? salesOrderId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(SalesPermissions.Read, entityId, cancellationToken);
        }
        else
        {
            session.Demand(SalesPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.DeliveryRequests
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

        if (salesOrderId is { } orderId)
        {
            query = query.Where(x => x.SalesOrderId == orderId);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (DeliveryRequestStatuses.Open
                or DeliveryRequestStatuses.PackedReady
                or DeliveryRequestStatuses.Packed
                or DeliveryRequestStatuses.Confirmed
                or DeliveryRequestStatuses.Delivered
                or DeliveryRequestStatuses.Cancelled))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a delivery request status.",
                    new Dictionary<string, string>
                    {
                        ["status"] = "open, packed_ready, packed, confirmed, delivered, or cancelled."
                    });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.DeliveryRequestLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.DeliveryRequestId))
                .ToListAsync(cancellationToken);

        var byDelivery = lineRows.GroupBy(x => x.DeliveryRequestId).ToDictionary(x => x.Key, x => x.ToList());
        var progress = await DeliveryFulfillmentQueries.ProgressAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(row => DeliveryRequestQueries.View(
                row,
                byDelivery.GetValueOrDefault(row.Id, []),
                progress.GetValueOrDefault(row.Id)))
            .ToList();

        return Results.Ok(new PageView<DeliveryRequestView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateDeliveryRequestRequest body,
        SalesDbContext database,
        IStockReservations reservations,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IWarehouseDirectory warehouses,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.SalesOrderId == Guid.Empty || body.WarehouseId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A sales order and a warehouse are required.",
                new Dictionary<string, string>
                {
                    ["salesOrderId"] = "Required.",
                    ["warehouseId"] = "Required."
                });
        }

        await scopeAuthorizer.DemandWarehouse(SalesPermissions.DeliveryManage, body.WarehouseId, cancellationToken);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A delivery request requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var shipDate = Format.EnsureDate(body.ShipDate, "shipDate");
        var requestedShipTo = SalesShipTo.Parse(body.ShipTo, "shipTo");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, body.SalesOrderId, cancellationToken);

        if (order.Status is not (SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved
            or SalesOrderStatuses.PartiallyDelivered
            or SalesOrderStatuses.PartiallyInvoiced))
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                $"A sales order in {order.Status} cannot deliver.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var orderLines = await SalesOrderQueries.LockLinesAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);
        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            orderLines,
            cancellationToken);
        orderLines = projection.Lines.ToList();

        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var itemSnapshots = (await items.GetMany(
                tenantId,
                orderLines.Select(x => x.ItemId).Distinct().ToArray(),
                cancellationToken))
            .ToDictionary(x => x.ItemId);
        var orderLineIds = orderLines.Select(x => x.Id).ToList();
        var openDeliveryRows = await (
                from openLine in database.DeliveryRequestLines.AsNoTracking()
                join openDelivery in database.DeliveryRequests.AsNoTracking() on openLine.DeliveryRequestId equals openDelivery.Id
                where openLine.TenantId == tenantId
                    && openDelivery.TenantId == tenantId
                    && (openDelivery.Status == DeliveryRequestStatuses.Open
                        || openDelivery.Status == DeliveryRequestStatuses.PackedReady
                        || openDelivery.Status == DeliveryRequestStatuses.Packed)
                    && orderLineIds.Contains(openLine.SalesOrderLineId)
                select new { openLine.SalesOrderLineId, openLine.RequestedQuantity })
            .ToListAsync(cancellationToken);
        var openRequestedByLine = openDeliveryRows
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.RequestedQuantity)));
        var requestedByLine = new Dictionary<Guid, decimal>();
        var deliveryRequestId = Guid.NewGuid();
        var prepared = new List<DeliveryRequestLine>(body.Lines.Count);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var payload = body.Lines[index];
            var field = $"lines[{index}]";

            if (!orderLineById.TryGetValue(payload.SalesOrderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The sales order line does not belong to this sales order.",
                    new Dictionary<string, string> { [$"{field}.salesOrderLineId"] = payload.SalesOrderLineId.ToString() });
            }

            if (orderLine.WarehouseId != body.WarehouseId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_WAREHOUSE_MISMATCH,
                    "The delivery warehouse must match the warehouse of every order line.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.salesOrderLineId"] = orderLine.Id.ToString(),
                        ["warehouseId"] = orderLine.WarehouseId.ToString()
                    });
            }

            var quantity = SalesFormat.ParseQuantity(payload.Quantity, orderLine.Uom, $"{field}.quantity");
            var lotId = payload.LotId ?? orderLine.LotId;
            var serialId = payload.SerialId ?? orderLine.SerialId;

            if (payload.LotId is not null && orderLine.LotId is not null && payload.LotId != orderLine.LotId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_MISMATCH,
                    "The delivery lot does not match the lot reserved for the sales order line.",
                    new Dictionary<string, string> { [$"{field}.lotId"] = "Must match the reserved lot." });
            }

            if (payload.SerialId is not null && orderLine.SerialId is not null && payload.SerialId != orderLine.SerialId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_MISMATCH,
                    "The delivery serial number does not match the serial reserved for the sales order line.",
                    new Dictionary<string, string> { [$"{field}.serialId"] = "Must match the reserved serial number." });
            }

            if (!itemSnapshots.TryGetValue(orderLine.ItemId, out var itemSnapshot))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No item matches the identifier.");
            }

            SalesItems.EnsureTracking(
                itemSnapshot,
                quantity.Value,
                lotId,
                serialId,
                field);

            var requested = Amounts.RoundQuantity(requestedByLine.GetValueOrDefault(orderLine.Id) + quantity.Value);
            var alreadyRequested = openRequestedByLine.GetValueOrDefault(orderLine.Id);
            var deliverable = Math.Max(
                0,
                Amounts.RoundQuantity(orderLine.ReservedQuantity - alreadyRequested));

            if (requested > deliverable)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_EXCEEDS_RESERVATION,
                    "The delivery quantity exceeds the reserved quantity of the line after open delivery requests.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity.value"] = deliverable.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["salesOrderLineId"] = orderLine.Id.ToString(),
                        ["reserved"] = orderLine.ReservedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["openRequested"] = alreadyRequested.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            requestedByLine[orderLine.Id] = requested;

            var storageLocationId = payload.StorageLocationId ?? orderLine.StorageLocationId;

            if (storageLocationId is null || storageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.SALES_STORAGE_LOCATION_REQUIRED,
                    "A storage location is required before goods can be issued.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = "Required." });
            }

            await SalesOrderLineValidation.EnsureWarehouseAsync(
                warehouses,
                scopeAuthorizer,
                SalesPermissions.DeliveryManage,
                tenantId,
                order.LegalEntityId,
                body.WarehouseId,
                storageLocationId,
                field,
                cancellationToken);

            prepared.Add(new DeliveryRequestLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                DeliveryRequestId = deliveryRequestId,
                LineNumber = index + 1,
                SalesOrderLineId = orderLine.Id,
                ItemId = orderLine.ItemId,
                LotId = lotId,
                SerialId = serialId,
                StorageLocationId = storageLocationId.Value,
                RequestedQuantity = quantity.Value,
                DeliveredQuantity = 0,
                Uom = quantity.Uom,
                UnitPrice = orderLine.UnitPrice,
                DiscountPercent = orderLine.DiscountPercent,
                Currency = orderLine.Currency,
                LineAmount = SalesFormat.LineAmount(quantity.Value, orderLine.UnitPrice, orderLine.DiscountPercent)
            });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "delivery", order.LegalEntityId),
            cancellationToken);
        var shipTo = requestedShipTo ?? SalesShipTo.FromOrder(order);

        var delivery = new DeliveryRequest
        {
            Id = deliveryRequestId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            SalesOrderId = order.Id,
            LegalEntityId = order.LegalEntityId,
            WarehouseId = body.WarehouseId,
            Status = DeliveryRequestStatuses.Open,
            ShipDate = shipDate,
            ShipToName = shipTo?.Name,
            ShipToLine1 = shipTo?.Line1,
            ShipToLine2 = shipTo?.Line2,
            ShipToCity = shipTo?.City,
            ShipToPostalCode = shipTo?.PostalCode,
            ShipToCountryCode = shipTo?.CountryCode,
            ShipToContactName = shipTo?.ContactName,
            ShipToContactEmail = shipTo?.ContactEmail,
            ShipToContactPhone = shipTo?.ContactPhone,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now
        };

        database.DeliveryRequests.Add(delivery);
        database.DeliveryRequestLines.AddRange(prepared);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "DeliveryRequested",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    deliveryRequestId,
                    delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    order.LegalEntityId,
                    order.CustomerId,
                    body.WarehouseId,
                    shipDate,
                    shipTo = SalesShipTo.View(
                        shipTo?.Name,
                        shipTo?.Line1,
                        shipTo?.Line2,
                        shipTo?.City,
                        shipTo?.PostalCode,
                        shipTo?.CountryCode,
                        shipTo?.ContactName,
                        shipTo?.ContactEmail,
                        shipTo?.ContactPhone),
                    lines = prepared.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.ItemId,
                        quantity = x.RequestedQuantity,
                        x.Uom,
                        x.LotId,
                        x.SerialId,
                        x.StorageLocationId
                    })
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                null,
                new { delivery.DocumentNumber, delivery.SalesOrderId, lineCount = prepared.Count }),
            cancellationToken);

        context.SetVersionHeader(delivery.Version);
        return Results.Created(
            $"/api/v1/delivery-requests/{delivery.Id}",
            DeliveryRequestQueries.View(delivery, prepared));
    }

    internal static async Task<IResult> Get(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var delivery = await DeliveryRequestQueries.FindAsync(
            database,
            session.RequiredTenantId,
            deliveryRequestId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No delivery request matches the identifier.");

        await scopeAuthorizer.Demand(SalesPermissions.Read, delivery.LegalEntityId, cancellationToken);

        var lines = await DeliveryRequestQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            deliveryRequestId,
            cancellationToken);
        var progress = await DeliveryFulfillmentQueries.ProgressAsync(
            database,
            session.RequiredTenantId,
            [deliveryRequestId],
            cancellationToken);

        context.SetVersionHeader(delivery.Version);
        return Results.Ok(DeliveryRequestQueries.View(
            delivery,
            lines,
            progress.GetValueOrDefault(deliveryRequestId)));
    }
}
