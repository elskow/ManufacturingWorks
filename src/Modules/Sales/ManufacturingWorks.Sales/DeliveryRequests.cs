using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Sales;

internal static class DeliveryRequestQueries
{
    internal static Task<DeliveryRequest?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken) =>
        database.DeliveryRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == deliveryRequestId,
                cancellationToken);

    internal static async Task<DeliveryRequest> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.delivery_requests
            WHERE tenant_id = {tenantId} AND id = {deliveryRequestId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.DeliveryRequests
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == deliveryRequestId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No delivery request matches the identifier.");
    }

    internal static Task<List<DeliveryRequestLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken) =>
        database.DeliveryRequestLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<List<DeliveryRequestLine>> LockLinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.delivery_request_lines
            WHERE tenant_id = {tenantId} AND delivery_request_id = {deliveryRequestId}
            ORDER BY line_number
            FOR UPDATE
            """,
            cancellationToken);

        return await database.DeliveryRequestLines
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
    }

    internal static DeliveryRequestView View(DeliveryRequest delivery, IEnumerable<DeliveryRequestLine> lines) => new(
        delivery.Id,
        delivery.DocumentNumber,
        delivery.SalesOrderId,
        delivery.LegalEntityId,
        delivery.WarehouseId,
        delivery.Status,
        delivery.ShipDate,
        delivery.ConfirmedAt,
        delivery.StockPostingId,
        delivery.StockPostingNumber,
        delivery.InvoiceId,
        delivery.InvoiceNumber,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new DeliveryRequestLineView(
                line.Id,
                line.LineNumber,
                line.SalesOrderLineId,
                line.ItemId,
                line.LotId,
                line.StorageLocationId,
                SalesFormat.Quantity(line.RequestedQuantity, line.Uom),
                SalesFormat.Quantity(line.DeliveredQuantity, line.Uom),
                SalesFormat.Money(line.UnitPrice, line.Currency),
                SalesFormat.Money(line.LineAmount, line.Currency)))
            .ToList(),
        delivery.Version);

    internal static async Task<DeliveryRequestView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        var delivery = await FindAsync(database, tenantId, deliveryRequestId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No delivery request matches the identifier.");

        var lines = await LinesAsync(database, tenantId, deliveryRequestId, cancellationToken);
        return View(delivery, lines);
    }
}

internal static class DeliveryRequestsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? salesOrderId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = SalesRequest.Limit(request);
        var cursor = SalesRequest.Cursor(request);

        var query = database.DeliveryRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (salesOrderId is { } orderId)
        {
            query = query.Where(x => x.SalesOrderId == orderId);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (DeliveryRequestStatuses.Open or DeliveryRequestStatuses.Confirmed))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status is not a delivery request status.",
                    new Dictionary<string, string> { ["status"] = "open or confirmed." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await SalesPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.DeliveryRequestLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.DeliveryRequestId))
                .ToListAsync(cancellationToken);

        var byDelivery = lineRows.GroupBy(x => x.DeliveryRequestId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(row => DeliveryRequestQueries.View(row, byDelivery.GetValueOrDefault(row.Id, [])))
            .ToList();

        return Results.Ok(new PageView<DeliveryRequestView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? SalesRequest.EncodeCursor(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateDeliveryRequestRequest body,
        SalesDbContext database,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.DeliveryManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.SalesOrderId == Guid.Empty || body.WarehouseId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A sales order and a warehouse are required.",
                new Dictionary<string, string>
                {
                    ["salesOrderId"] = "Required.",
                    ["warehouseId"] = "Required.",
                });
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A delivery request requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var shipDate = SalesFormat.EnsureDate(body.ShipDate, "shipDate");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, body.SalesOrderId, cancellationToken);

        if (order.Status is not (SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved
            or SalesOrderStatuses.PartiallyDelivered))
        {
            throw new Rejection(
                "SALES_ORDER_TRANSITION_INVALID",
                $"A sales order in {order.Status} cannot deliver.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var orderLines = await SalesOrderQueries.LockLinesAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);

        var orderLineById = orderLines.ToDictionary(x => x.Id);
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
                    "PLATFORM_RESOURCE_NOT_FOUND",
                    "The sales order line does not belong to this sales order.",
                    new Dictionary<string, string> { [$"{field}.salesOrderLineId"] = payload.SalesOrderLineId.ToString() });
            }

            if (orderLine.WarehouseId != body.WarehouseId)
            {
                throw new Rejection(
                    "SALES_DELIVERY_WAREHOUSE_MISMATCH",
                    "The delivery warehouse must match the warehouse of every order line.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.salesOrderLineId"] = orderLine.Id.ToString(),
                        ["warehouseId"] = orderLine.WarehouseId.ToString(),
                    });
            }

            var quantity = SalesFormat.ParseQuantity(payload.Quantity, orderLine.Uom, $"{field}.quantity");
            var requested = SalesFormat.RoundQuantity(requestedByLine.GetValueOrDefault(orderLine.Id) + quantity.Value);
            var deliverable = SalesFormat.RoundQuantity(orderLine.ReservedQuantity);

            if (requested > deliverable)
            {
                throw new Rejection(
                    "SALES_DELIVERY_EXCEEDS_RESERVATION",
                    "The delivery quantity exceeds the reserved quantity of the line.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity.value"] = deliverable.ToString("0.000000"),
                        ["salesOrderLineId"] = orderLine.Id.ToString(),
                    });
            }

            requestedByLine[orderLine.Id] = requested;

            var storageLocationId = payload.StorageLocationId ?? orderLine.StorageLocationId;

            if (storageLocationId is null || storageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    "SALES_STORAGE_LOCATION_REQUIRED",
                    "A storage location is required before goods can be issued.",
                    new Dictionary<string, string> { [$"{field}.storageLocationId"] = "Required." });
            }

            prepared.Add(new DeliveryRequestLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                DeliveryRequestId = deliveryRequestId,
                LineNumber = index + 1,
                SalesOrderLineId = orderLine.Id,
                ItemId = orderLine.ItemId,
                LotId = payload.LotId ?? orderLine.LotId,
                StorageLocationId = storageLocationId.Value,
                RequestedQuantity = quantity.Value,
                DeliveredQuantity = 0,
                Uom = quantity.Uom,
                UnitPrice = orderLine.UnitPrice,
                DiscountPercent = orderLine.DiscountPercent,
                Currency = orderLine.Currency,
                LineAmount = SalesFormat.LineAmount(quantity.Value, orderLine.UnitPrice, orderLine.DiscountPercent),
            });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "delivery", order.LegalEntityId),
            cancellationToken);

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
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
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
                    lines = prepared.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.ItemId,
                        quantity = x.RequestedQuantity,
                        x.Uom,
                        x.LotId,
                        x.StorageLocationId,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "created",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                null,
                new { delivery.DocumentNumber, delivery.SalesOrderId, lineCount = prepared.Count }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, delivery.Version);
        return Results.Created(
            $"/api/v1/delivery-requests/{delivery.Id}",
            DeliveryRequestQueries.View(delivery, prepared));
    }

    internal static async Task<IResult> Get(
        Guid deliveryRequestId,
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var delivery = await DeliveryRequestQueries.FindAsync(
            database,
            session.RequiredTenantId,
            deliveryRequestId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No delivery request matches the identifier.");

        var lines = await DeliveryRequestQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            deliveryRequestId,
            cancellationToken);

        SalesRequest.SetVersionHeader(context, delivery.Version);
        return Results.Ok(DeliveryRequestQueries.View(delivery, lines));
    }
}
