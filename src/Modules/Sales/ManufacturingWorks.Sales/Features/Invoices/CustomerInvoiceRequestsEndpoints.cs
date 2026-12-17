using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class CustomerInvoiceRequestsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? salesOrderId,
        Guid? deliveryRequestId,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.CustomerInvoiceRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (salesOrderId is { } orderId)
        {
            query = query.Where(x => x.SalesOrderId == orderId);
        }

        if (deliveryRequestId is { } deliveryId)
        {
            query = query.Where(x => x.DeliveryRequestId == deliveryId);
        }

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (CustomerInvoiceRequestStatuses.Requested
                or CustomerInvoiceRequestStatuses.Posted
                or CustomerInvoiceRequestStatuses.Failed))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a customer invoice request status.",
                    new Dictionary<string, string> { ["status"] = "requested, posted, or failed." });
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
            : await database.CustomerInvoiceRequestLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.CustomerInvoiceRequestId))
                .ToListAsync(cancellationToken);

        var byRequest = lineRows.GroupBy(x => x.CustomerInvoiceRequestId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(row => CustomerInvoiceRequestQueries.View(row, byRequest.GetValueOrDefault(row.Id, [])))
            .ToList();

        return Results.Ok(new PageView<CustomerInvoiceRequestView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateCustomerInvoiceRequestRequest body,
        SalesDbContext database,
        IItemCatalog items,
        ICustomerInvoicing invoicing,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.DeliveryManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var idempotencyKey = request.IdempotencyKey();

        if (body.SalesOrderId == Guid.Empty || body.DeliveryRequestId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A sales order and a delivery request are required.",
                new Dictionary<string, string>
                {
                    ["salesOrderId"] = "Required.",
                    ["deliveryRequestId"] = "Required.",
                });
        }

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Operation == "customer_invoice_request"
                    && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                database,
                tenantId,
                replay.ResourceId,
                cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var delivery = await DeliveryRequestQueries.LockAsync(
            database,
            tenantId,
            body.DeliveryRequestId,
            cancellationToken);

        if (delivery.SalesOrderId != body.SalesOrderId)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_ORDER_MISMATCH,
                "The delivery request does not belong to the sales order.",
                new Dictionary<string, string> { ["deliveryRequestId"] = delivery.Id.ToString() });
        }

        if (delivery.Status != DeliveryRequestStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_NOT_CONFIRMED,
                "A customer invoice is requested only for a confirmed delivery.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var existing = await database.CustomerInvoiceRequests
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DeliveryRequestId == delivery.Id,
                cancellationToken);

        if (existing is not null && existing.Status == CustomerInvoiceRequestStatuses.Posted)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                database,
                tenantId,
                existing.Id,
                cancellationToken));
        }

        var order = await SalesOrderQueries.LockAsync(database, tenantId, delivery.SalesOrderId, cancellationToken);
        var orderLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var deliveryLines = await DeliveryRequestQueries.LinesAsync(database, tenantId, delivery.Id, cancellationToken);

        var attempt = await CustomerInvoiceAttempts.RunAsync(
            items,
            invoicing,
            delivery,
            order,
            deliveryLines,
            cancellationToken);
        var invoice = attempt.Invoice;
        var succeeded = invoice is not null;
        var netFromLines = Amounts.RoundMoney(deliveryLines.Sum(x => x.LineAmount));
        var invoiceRequestId = existing?.Id ?? Guid.NewGuid();

        var updatedRequest = new CustomerInvoiceRequest
        {
            Id = invoiceRequestId,
            TenantId = tenantId,
            SalesOrderId = order.Id,
            DeliveryRequestId = delivery.Id,
            CustomerId = order.CustomerId,
            LegalEntityId = delivery.LegalEntityId,
            Currency = invoice?.Currency ?? existing?.Currency ?? order.Currency,
            NetAmount = invoice is null ? netFromLines : Amounts.RoundMoney(invoice.NetAmount),
            TaxAmount = invoice is null ? 0m : Amounts.RoundMoney(invoice.TaxAmount),
            TotalAmount = invoice is null ? netFromLines : Amounts.RoundMoney(invoice.TotalAmount),
            Status = succeeded ? CustomerInvoiceRequestStatuses.Posted : CustomerInvoiceRequestStatuses.Failed,
            RequestedAt = existing?.RequestedAt ?? now,
            FailureCode = succeeded ? null : attempt.FailureCode ?? RejectionCodes.SALES_INVOICE_UNAVAILABLE,
            InvoiceId = invoice?.InvoiceId,
            InvoiceNumber = invoice?.Number,
            CreatedBy = existing?.CreatedBy ?? session.UserId,
        };

        if (existing is null)
        {
            database.CustomerInvoiceRequests.Add(updatedRequest);
        }
        else
        {
            database.Entry(existing).CurrentValues.SetValues(updatedRequest);
            await database.CustomerInvoiceRequestLines
                .Where(x => x.TenantId == tenantId && x.CustomerInvoiceRequestId == invoiceRequestId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        var invoiceLines = deliveryLines
            .Select((line, index) => new CustomerInvoiceRequestLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CustomerInvoiceRequestId = invoiceRequestId,
                LineNumber = index + 1,
                SalesOrderLineId = line.SalesOrderLineId,
                ItemId = line.ItemId,
                Quantity = line.RequestedQuantity,
                Uom = line.Uom,
                UnitPrice = Amounts.RoundMoney(SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent)),
                LineAmount = line.LineAmount,
                TaxCode = attempt.TaxCodes.TryGetValue(line.ItemId, out var taxCode) ? taxCode : null,
                Description = null,
            })
            .ToList();

        database.CustomerInvoiceRequestLines.AddRange(invoiceLines);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "customer_invoice_request",
            Key = idempotencyKey,
            ResourceId = invoiceRequestId,
            CreatedAt = now,
        });

        if (invoice is { } issued)
        {
            var updatedDelivery = delivery with
            {
                Version = delivery.Version + 1,
                InvoiceId = issued.InvoiceId,
                InvoiceNumber = issued.Number,
                UpdatedAt = now,
            };

            database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);

            var requestedByOrderLine = deliveryLines
                .GroupBy(x => x.SalesOrderLineId)
                .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.RequestedQuantity)));

            foreach (var (orderLineId, requested) in requestedByOrderLine)
            {
                if (!orderLineById.TryGetValue(orderLineId, out var line))
                {
                    continue;
                }

                var amount = Amounts.RoundMoney(
                    deliveryLines
                        .Where(x => x.SalesOrderLineId == orderLineId)
                        .Sum(x => x.LineAmount));
                var updatedLine = line with
                {
                    InvoicedQuantity = Amounts.RoundQuantity(line.InvoicedQuantity + requested),
                    InvoicedAmount = Amounts.RoundMoney(line.InvoicedAmount + amount),
                };

                database.Entry(line).CurrentValues.SetValues(updatedLine);
                orderLineById[orderLineId] = updatedLine;
            }

            var updatedOrderLines = orderLineById.Values.ToList();
            var allInvoiced = updatedOrderLines.All(
                x => x.InvoicedQuantity + x.CancelledQuantity >= x.OrderedQuantity);
            var nextStatus = OrderLifecycle.AfterDelivery(updatedOrderLines, order.Status, allInvoiced);

            if (nextStatus != order.Status)
            {
                if (nextStatus == SalesOrderStatuses.Invoiced && order.Status != SalesOrderStatuses.Delivered)
                {
                    OrderLifecycle.EnsureTransition(order.Status, SalesOrderStatuses.Delivered);
                    OrderLifecycle.EnsureTransition(SalesOrderStatuses.Delivered, SalesOrderStatuses.Invoiced);
                }
                else
                {
                    OrderLifecycle.EnsureTransition(order.Status, nextStatus);
                }
            }

            var updatedOrder = order with
            {
                Version = order.Version + 1,
                Status = nextStatus,
                UpdatedAt = now,
            };

            database.Entry(order).CurrentValues.SetValues(updatedOrder);

            var eventId = Guid.NewGuid();

            Outbox.Add(
                database,
                Outbox.Create(
                    tenantId,
                    eventId,
                    "CustomerInvoiceRequested",
                    new
                    {
                        eventId,
                        tenantId,
                        occurredAt = now,
                        invoiceRequestId,
                        deliveryRequestId = delivery.Id,
                        deliveryNumber = delivery.DocumentNumber,
                        salesOrderId = order.Id,
                        orderNumber = order.DocumentNumber,
                        order.CustomerId,
                        delivery.LegalEntityId,
                        invoiceId = issued.InvoiceId,
                        invoiceNumber = issued.Number,
                        currency = issued.Currency,
                        netAmount = issued.NetAmount,
                        taxAmount = issued.TaxAmount,
                        totalAmount = issued.TotalAmount,
                        idempotencyKey = attempt.IdempotencyKey,
                        lines = invoiceLines.Select(x => new
                        {
                            x.SalesOrderLineId,
                            x.ItemId,
                            x.Quantity,
                            x.Uom,
                            x.UnitPrice,
                            x.LineAmount,
                        }),
                    },
                    now,
                    SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var concurrent = await database.CustomerInvoiceRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.DeliveryRequestId == delivery.Id,
                    cancellationToken);

            if (concurrent is null)
            {
                throw;
            }

            return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                database,
                tenantId,
                concurrent.Id,
                cancellationToken));
        }

        await auditTrail.Append(
            new AuditEntry(
                succeeded ? "requested" : "failed",
                "CustomerInvoiceRequest",
                invoiceRequestId,
                delivery.LegalEntityId,
                null,
                new
                {
                    updatedRequest.InvoiceNumber,
                    updatedRequest.TotalAmount,
                    updatedRequest.Status,
                    updatedRequest.FailureCode,
                    deliveryRequestId = delivery.Id,
                }),
            cancellationToken);

        var view = await CustomerInvoiceRequestQueries.ViewAsync(database, tenantId, invoiceRequestId, cancellationToken);

        return existing is null
            ? Results.Created($"/api/v1/customer-invoice-requests/{invoiceRequestId}", view)
            : Results.Ok(view);
    }
}
