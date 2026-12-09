using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Sales;

internal static class SalesReturnQueries
{
    internal static Task<SalesReturn?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken) =>
        database.SalesReturns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesReturnId,
                cancellationToken);

    internal static async Task<SalesReturn> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.sales_returns
            WHERE tenant_id = {tenantId} AND id = {salesReturnId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.SalesReturns
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesReturnId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No sales return matches the identifier.");
    }

    internal static Task<List<SalesReturnLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken) =>
        database.SalesReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SalesReturnId == salesReturnId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static SalesReturnView View(SalesReturn salesReturn, IEnumerable<SalesReturnLine> lines) => new(
        salesReturn.Id,
        salesReturn.DocumentNumber,
        salesReturn.SalesOrderId,
        salesReturn.DeliveryRequestId,
        salesReturn.CustomerId,
        salesReturn.LegalEntityId,
        salesReturn.Status,
        salesReturn.Reason,
        salesReturn.AuthorizedAt,
        salesReturn.StockPostingId,
        salesReturn.StockPostingNumber,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new SalesReturnLineView(
                line.Id,
                line.LineNumber,
                line.SalesOrderLineId,
                line.DeliveryRequestLineId,
                line.ItemId,
                line.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.Uom,
                SalesFormat.Quantity(line.Quantity, line.Uom),
                SalesFormat.Money(line.UnitPrice, line.Currency),
                SalesFormat.Money(line.LineAmount, line.Currency)))
            .ToList(),
        salesReturn.Version);

    internal static async Task<SalesReturnView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesReturnId,
        CancellationToken cancellationToken)
    {
        var salesReturn = await FindAsync(database, tenantId, salesReturnId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No sales return matches the identifier.");

        var lines = await LinesAsync(database, tenantId, salesReturnId, cancellationToken);
        return View(salesReturn, lines);
    }
}

internal static class SalesReturnsEndpoints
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

        var query = database.SalesReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (salesOrderId is { } orderId)
        {
            query = query.Where(x => x.SalesOrderId == orderId);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (SalesReturnStatuses.Draft or SalesReturnStatuses.Authorized))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status is not a sales return status.",
                    new Dictionary<string, string> { ["status"] = "draft or authorized." });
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
            : await database.SalesReturnLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.SalesReturnId))
                .ToListAsync(cancellationToken);

        var byReturn = lineRows.GroupBy(x => x.SalesReturnId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(row => SalesReturnQueries.View(row, byReturn.GetValueOrDefault(row.Id, [])))
            .ToList();

        return Results.Ok(new PageView<SalesReturnView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? SalesRequest.EncodeCursor(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateSalesReturnRequest body,
        SalesDbContext database,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.ReturnManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.SalesOrderId == Guid.Empty || body.DeliveryRequestId == Guid.Empty)
        {
            throw new Rejection(
                "SALES_RETURN_DELIVERY_REQUIRED",
                "A sales return requires an original delivery.",
                new Dictionary<string, string> { ["deliveryRequestId"] = "Required." });
        }

        var reason = SalesFormat.Text(body.Reason, "reason", 500, true);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A sales return requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, body.SalesOrderId, cancellationToken);
        var orderLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var delivery = await DeliveryRequestQueries.LockAsync(
            database,
            tenantId,
            body.DeliveryRequestId,
            cancellationToken);

        if (delivery.SalesOrderId != order.Id)
        {
            throw new Rejection(
                "SALES_RETURN_DELIVERY_REQUIRED",
                "The delivery request does not belong to the sales order.",
                new Dictionary<string, string> { ["deliveryRequestId"] = delivery.Id.ToString() });
        }

        if (delivery.Status != DeliveryRequestStatuses.Confirmed)
        {
            throw new Rejection(
                "SALES_RETURN_DELIVERY_REQUIRED",
                "A sales return requires a confirmed delivery.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            delivery.Id,
            cancellationToken);

        var deliveryLineById = deliveryLines.ToDictionary(x => x.Id);
        var requestedByLine = new Dictionary<Guid, decimal>();
        var salesReturnId = Guid.NewGuid();
        var prepared = new List<SalesReturnLine>(body.Lines.Count);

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

            var deliveryLine = payload.DeliveryRequestLineId is { } deliveryLineId
                ? deliveryLineById.GetValueOrDefault(deliveryLineId)
                : deliveryLines.FirstOrDefault(x => x.SalesOrderLineId == orderLine.Id);

            if (deliveryLine is null)
            {
                throw new Rejection(
                    "SALES_RETURN_DELIVERY_REQUIRED",
                    "The return line must reference a line of the original delivery.",
                    new Dictionary<string, string> { [$"{field}.deliveryRequestLineId"] = "Required." });
            }

            if (payload.ItemId != Guid.Empty && payload.ItemId != orderLine.ItemId)
            {
                throw new Rejection(
                    "SALES_RETURN_ITEM_MISMATCH",
                    "The return line item does not match the sales order line.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = orderLine.ItemId.ToString() });
            }

            var quantity = SalesFormat.ParseQuantity(payload.Quantity, orderLine.Uom, $"{field}.quantity");
            var requested = SalesFormat.RoundQuantity(requestedByLine.GetValueOrDefault(orderLine.Id) + quantity.Value);
            var returnable = SalesFormat.RoundQuantity(orderLine.DeliveredQuantity - orderLine.ReturnedQuantity);

            if (requested > returnable)
            {
                throw new Rejection(
                    "SALES_RETURN_EXCEEDS_DELIVERED",
                    "The return quantity exceeds the delivered quantity minus the quantity already returned.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity.value"] = returnable.ToString("0.000000"),
                        ["salesOrderLineId"] = orderLine.Id.ToString(),
                    });
            }

            requestedByLine[orderLine.Id] = requested;

            prepared.Add(new SalesReturnLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SalesReturnId = salesReturnId,
                LineNumber = index + 1,
                SalesOrderLineId = orderLine.Id,
                DeliveryRequestLineId = deliveryLine.Id,
                ItemId = orderLine.ItemId,
                WarehouseId = orderLine.WarehouseId,
                StorageLocationId = payload.StorageLocationId ?? orderLine.StorageLocationId ?? deliveryLine.StorageLocationId,
                LotId = payload.LotId ?? deliveryLine.LotId,
                Uom = quantity.Uom,
                Quantity = quantity.Value,
                UnitPrice = orderLine.UnitPrice,
                DiscountPercent = orderLine.DiscountPercent,
                Currency = orderLine.Currency,
                LineAmount = SalesFormat.LineAmount(quantity.Value, orderLine.UnitPrice, orderLine.DiscountPercent),
            });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "sales_return", order.LegalEntityId),
            cancellationToken);

        var salesReturn = new SalesReturn
        {
            Id = salesReturnId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            SalesOrderId = order.Id,
            DeliveryRequestId = delivery.Id,
            CustomerId = order.CustomerId,
            LegalEntityId = order.LegalEntityId,
            Status = SalesReturnStatuses.Draft,
            Reason = reason,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.SalesReturns.Add(salesReturn);
        database.SalesReturnLines.AddRange(prepared);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesReturnCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesReturnId,
                    salesReturn.DocumentNumber,
                    salesOrderId = order.Id,
                    deliveryRequestId = delivery.Id,
                    salesReturn.LegalEntityId,
                    salesReturn.CustomerId,
                    reason,
                    lines = prepared.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.DeliveryRequestLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.LotId,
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
                "SalesReturn",
                salesReturn.Id,
                salesReturn.LegalEntityId,
                null,
                new { salesReturn.DocumentNumber, salesReturn.DeliveryRequestId, lineCount = prepared.Count }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, salesReturn.Version);
        return Results.Created(
            $"/api/v1/sales-returns/{salesReturn.Id}",
            SalesReturnQueries.View(salesReturn, prepared));
    }

    internal static async Task<IResult> Authorize(
        Guid salesReturnId,
        SalesDbContext database,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.ReturnManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var salesReturn = await SalesReturnQueries.LockAsync(database, tenantId, salesReturnId, cancellationToken);

        if (salesReturn.Status == SalesReturnStatuses.Authorized)
        {
            await transaction.RollbackAsync(cancellationToken);
            var authorizedLines = await SalesReturnQueries.LinesAsync(
                database,
                tenantId,
                salesReturnId,
                cancellationToken);

            SalesRequest.SetVersionHeader(context, salesReturn.Version);
            return Results.Ok(SalesReturnQueries.View(salesReturn, authorizedLines));
        }

        SalesRequest.RequireVersion(request, salesReturn.Version);

        if (salesReturn.Status != SalesReturnStatuses.Draft)
        {
            throw new Rejection(
                "SALES_RETURN_TRANSITION_INVALID",
                $"A sales return in {salesReturn.Status} cannot be authorized.",
                new Dictionary<string, string> { ["status"] = salesReturn.Status });
        }

        var movements = services.GetService<IStockMovementPostings>()
            ?? throw new Rejection(
                "SALES_INVENTORY_UNAVAILABLE",
                "Authorizing a sales return requires the Inventory stock movement contract.");

        var lines = await SalesReturnQueries.LinesAsync(
            database,
            tenantId,
            salesReturnId,
            cancellationToken);

        var orderLines = await SalesOrderQueries.LockLinesAsync(
            database,
            tenantId,
            salesReturn.SalesOrderId,
            cancellationToken);

        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var requestedByLine = lines
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(x => x.Key, x => SalesFormat.RoundQuantity(x.Sum(y => y.Quantity)));

        foreach (var (orderLineId, requested) in requestedByLine)
        {
            if (!orderLineById.TryGetValue(orderLineId, out var orderLine))
            {
                throw new Rejection(
                    "PLATFORM_RESOURCE_NOT_FOUND",
                    "The sales order line does not belong to the sales order.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = orderLineId.ToString() });
            }

            var returnable = SalesFormat.RoundQuantity(orderLine.DeliveredQuantity - orderLine.ReturnedQuantity);

            if (requested > returnable)
            {
                throw new Rejection(
                    "SALES_RETURN_EXCEEDS_DELIVERED",
                    "The return quantity exceeds the delivered quantity minus the quantity already returned.",
                    new Dictionary<string, string>
                    {
                        ["salesOrderLineId"] = orderLineId.ToString(),
                        ["returnable"] = returnable.ToString("0.000000"),
                        ["requested"] = requested.ToString("0.000000"),
                    });
            }
        }

        var movement = await movements.PostSalesReturnReceipt(
            new StockMovementRequest(
                $"sales-return:{salesReturn.Id}",
                salesReturn.LegalEntityId,
                new DocumentReference("Sales", "sales_return", salesReturn.Id)
                {
                    DocumentNumber = salesReturn.DocumentNumber,
                    Version = salesReturn.Version,
                },
                lines
                    .Select(line => new StockMovementLine(
                        line.ItemId,
                        line.Quantity,
                        line.Uom,
                        line.WarehouseId,
                        line.StorageLocationId,
                        null,
                        line.LotId))
                    .ToList()),
            cancellationToken);

        foreach (var (orderLineId, requested) in requestedByLine)
        {
            var line = orderLineById[orderLineId];
            var updatedLine = line with
            {
                ReturnedQuantity = SalesFormat.RoundQuantity(line.ReturnedQuantity + requested),
            };

            database.Entry(line).CurrentValues.SetValues(updatedLine);
        }

        var updated = salesReturn with
        {
            Version = salesReturn.Version + 1,
            Status = SalesReturnStatuses.Authorized,
            AuthorizedAt = now,
            StockPostingId = movement.PostingId,
            StockPostingNumber = movement.DocumentNumber,
            UpdatedAt = now,
        };

        database.Entry(salesReturn).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesReturnAuthorized",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesReturnId = salesReturn.Id,
                    salesReturn.DocumentNumber,
                    salesReturn.SalesOrderId,
                    salesReturn.DeliveryRequestId,
                    salesReturn.LegalEntityId,
                    salesReturn.CustomerId,
                    authorizedAt = now,
                    stockPostingId = movement.PostingId,
                    stockPostingNumber = movement.DocumentNumber,
                    lines = lines.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.DeliveryRequestLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.LotId,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "authorized",
                "SalesReturn",
                salesReturn.Id,
                salesReturn.LegalEntityId,
                new { status = salesReturn.Status, salesReturn.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    stockPostingId = movement.PostingId,
                    authorizedAt = now,
                }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(SalesReturnQueries.View(updated, lines));
    }
}
