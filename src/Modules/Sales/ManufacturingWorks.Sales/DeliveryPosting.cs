using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Sales;

internal static class DeliveryPosting
{
    internal static async Task<IResult> Confirm(
        Guid deliveryRequestId,
        SalesDbContext database,
        IItemCatalog items,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.DeliveryManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, deliveryRequestId, cancellationToken);

        if (delivery.Status == DeliveryRequestStatuses.Confirmed)
        {
            await transaction.RollbackAsync(cancellationToken);
            var confirmedLines = await DeliveryRequestQueries.LinesAsync(
                database,
                tenantId,
                deliveryRequestId,
                cancellationToken);

            SalesRequest.SetVersionHeader(context, delivery.Version);
            return Results.Ok(DeliveryRequestQueries.View(delivery, confirmedLines));
        }

        SalesRequest.RequireVersion(request, delivery.Version);

        if (delivery.Status != DeliveryRequestStatuses.Open)
        {
            throw new Rejection(
                "SALES_DELIVERY_TRANSITION_INVALID",
                $"A delivery request in {delivery.Status} cannot be confirmed.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var invoicing = services.GetService<ICustomerInvoicing>()
            ?? throw new Rejection(
                "SALES_INVOICE_UNAVAILABLE",
                "Delivery confirmation requires the Accounting customer invoicing contract.");

        var movements = services.GetService<IStockMovementPostings>()
            ?? throw new Rejection(
                "SALES_INVENTORY_UNAVAILABLE",
                "Delivery confirmation requires the Inventory stock movement contract.");

        var reservations = services.GetService<IStockReservations>()
            ?? throw new Rejection(
                "SALES_INVENTORY_UNAVAILABLE",
                "Delivery confirmation requires the Inventory reservation contract.");

        var deliveryLines = await DeliveryRequestQueries.LockLinesAsync(
            database,
            tenantId,
            deliveryRequestId,
            cancellationToken);

        var order = await SalesOrderQueries.LockAsync(
            database,
            tenantId,
            delivery.SalesOrderId,
            cancellationToken);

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
        var requestedByOrderLine = deliveryLines
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(x => x.Key, x => SalesFormat.RoundQuantity(x.Sum(y => y.RequestedQuantity)));

        foreach (var (orderLineId, requested) in requestedByOrderLine)
        {
            if (!orderLineById.TryGetValue(orderLineId, out var orderLine))
            {
                throw new Rejection(
                    "PLATFORM_RESOURCE_NOT_FOUND",
                    "The sales order line does not belong to this sales order.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = orderLineId.ToString() });
            }

            if (orderLine.ReservationId is null)
            {
                throw new Rejection(
                    "SALES_RESERVATION_MISSING",
                    "Every delivery line requires an open stock reservation.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = orderLineId.ToString() });
            }

            var deliverable = SalesFormat.RoundQuantity(orderLine.ReservedQuantity);

            if (requested > deliverable)
            {
                throw new Rejection(
                    "SALES_DELIVERY_EXCEEDS_RESERVATION",
                    "The delivery quantity exceeds the reserved quantity of the line.",
                    new Dictionary<string, string>
                    {
                        ["salesOrderLineId"] = orderLineId.ToString(),
                        ["reserved"] = deliverable.ToString("0.000000"),
                        ["requested"] = requested.ToString("0.000000"),
                    });
            }
        }

        var taxCodes = new Dictionary<Guid, string>();

        foreach (var itemId in deliveryLines.Select(x => x.ItemId).Distinct())
        {
            var settings = await items.GetCompanySettings(itemId, delivery.LegalEntityId, cancellationToken);

            if (string.IsNullOrWhiteSpace(settings.DefaultTaxCode))
            {
                throw new Rejection(
                    "SALES_TAX_CODE_MISSING",
                    "Every delivered item requires a default tax code for the legal entity.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }

            taxCodes[itemId] = settings.DefaultTaxCode;
        }

        var movement = await movements.PostGoodsIssue(
            new StockMovementRequest(
                $"sales-issue:{delivery.Id}",
                delivery.LegalEntityId,
                new DocumentReference("Sales", "delivery", delivery.Id)
                {
                    DocumentNumber = delivery.DocumentNumber,
                    Version = delivery.Version,
                },
                deliveryLines
                    .Select(line => new StockMovementLine(
                        line.ItemId,
                        line.RequestedQuantity,
                        line.Uom,
                        delivery.WarehouseId,
                        line.StorageLocationId,
                        null,
                        line.LotId))
                    .ToList()),
            cancellationToken);

        var consumedByOrderLine = new Dictionary<Guid, decimal>();

        foreach (var line in deliveryLines)
        {
            var orderLine = orderLineById[line.SalesOrderLineId];
            var consumption = await reservations.Consume(
                new ReservationConsumptionRequest(
                    $"sales-consume:{delivery.Id}:{line.Id}",
                    orderLine.ReservationId!.Value,
                    line.RequestedQuantity),
                cancellationToken);

            if (consumption.ConsumedQuantity != SalesFormat.RoundQuantity(line.RequestedQuantity))
            {
                throw new Rejection(
                    "INVENTORY_RESERVATION_EXCEEDS_OPEN",
                    "The reservation did not cover the whole delivered quantity.",
                    new Dictionary<string, string>
                    {
                        ["reservationId"] = orderLine.ReservationId.Value.ToString(),
                        ["consumed"] = consumption.ConsumedQuantity.ToString("0.000000"),
                        ["requested"] = line.RequestedQuantity.ToString("0.000000"),
                    });
            }

            consumedByOrderLine[line.SalesOrderLineId] = SalesFormat.RoundQuantity(
                consumedByOrderLine.GetValueOrDefault(line.SalesOrderLineId) + consumption.ConsumedQuantity);
        }

        ManufacturingWorks.Contracts.Accounting.CustomerInvoiceResult invoice;

        try
        {
            invoice = await invoicing.RequestInvoice(
                new ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest(
                    $"sales-invoice:{delivery.Id}",
                    delivery.LegalEntityId,
                    order.CustomerId,
                    delivery.Id,
                    delivery.DocumentNumber,
                    delivery.ShipDate,
                    order.Currency,
                    null,
                    deliveryLines
                        .Select(line => new CustomerInvoiceLine(
                            line.ItemId,
                            line.RequestedQuantity,
                            line.Uom,
                            SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent),
                            taxCodes[line.ItemId],
                            null))
                        .ToList()),
                cancellationToken);
        }
        catch (Rejection)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new Rejection(
                "SALES_INVOICE_UNAVAILABLE",
                $"The customer invoice could not be requested: {exception.Message}");
        }

        var invoiceRequestId = Guid.NewGuid();

        var invoiceRequest = new CustomerInvoiceRequest
        {
            Id = invoiceRequestId,
            TenantId = tenantId,
            SalesOrderId = order.Id,
            DeliveryRequestId = delivery.Id,
            CustomerId = order.CustomerId,
            LegalEntityId = delivery.LegalEntityId,
            Currency = invoice.Currency,
            NetAmount = SalesFormat.RoundMoney(invoice.NetAmount),
            TaxAmount = SalesFormat.RoundMoney(invoice.TaxAmount),
            TotalAmount = SalesFormat.RoundMoney(invoice.TotalAmount),
            Status = CustomerInvoiceRequestStatuses.Posted,
            RequestedAt = now,
            InvoiceId = invoice.InvoiceId,
            InvoiceNumber = invoice.Number,
            CreatedBy = session.UserId,
        };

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
                UnitPrice = SalesFormat.RoundMoney(SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent)),
                LineAmount = line.LineAmount,
                TaxCode = taxCodes[line.ItemId],
                Description = null,
            })
            .ToList();

        for (var index = 0; index < deliveryLines.Count; index++)
        {
            var line = deliveryLines[index];
            var updatedLine = line with { DeliveredQuantity = line.RequestedQuantity };
            database.Entry(line).CurrentValues.SetValues(updatedLine);
            deliveryLines[index] = updatedLine;
        }

        foreach (var (orderLineId, requested) in requestedByOrderLine)
        {
            var line = orderLineById[orderLineId];
            var amount = SalesFormat.RoundMoney(
                deliveryLines
                    .Where(x => x.SalesOrderLineId == orderLineId)
                    .Sum(x => x.LineAmount));

            var updatedLine = line with
            {
                ReservedQuantity = Math.Max(
                    0,
                    SalesFormat.RoundQuantity(
                        line.ReservedQuantity - consumedByOrderLine.GetValueOrDefault(orderLineId))),
                DeliveredQuantity = SalesFormat.RoundQuantity(line.DeliveredQuantity + requested),
                InvoicedQuantity = SalesFormat.RoundQuantity(line.InvoicedQuantity + requested),
                InvoicedAmount = SalesFormat.RoundMoney(line.InvoicedAmount + amount),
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

        var updatedDelivery = delivery with
        {
            Version = delivery.Version + 1,
            Status = DeliveryRequestStatuses.Confirmed,
            ConfirmedAt = now,
            StockPostingId = movement.PostingId,
            StockPostingNumber = movement.DocumentNumber,
            InvoiceId = invoice.InvoiceId,
            InvoiceNumber = invoice.Number,
            UpdatedAt = now,
        };

        database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);
        database.CustomerInvoiceRequests.Add(invoiceRequest);
        database.CustomerInvoiceRequestLines.AddRange(invoiceLines);

        var confirmedEventId = Guid.NewGuid();
        var invoicedEventId = Guid.NewGuid();
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor);

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                confirmedEventId,
                "DeliveryConfirmed",
                new
                {
                    eventId = confirmedEventId,
                    tenantId,
                    occurredAt = now,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    delivery.LegalEntityId,
                    order.CustomerId,
                    delivery.WarehouseId,
                    shipDate = delivery.ShipDate,
                    confirmedAt = now,
                    stockPostingId = movement.PostingId,
                    stockPostingNumber = movement.DocumentNumber,
                    invoiceId = invoice.InvoiceId,
                    invoiceNumber = invoice.Number,
                    lines = deliveryLines.Select(x => new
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
                correlationId));

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                invoicedEventId,
                "CustomerInvoiceRequested",
                new
                {
                    eventId = invoicedEventId,
                    tenantId,
                    occurredAt = now,
                    invoiceRequestId,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    order.CustomerId,
                    delivery.LegalEntityId,
                    invoiceId = invoice.InvoiceId,
                    invoiceNumber = invoice.Number,
                    currency = invoice.Currency,
                    netAmount = invoice.NetAmount,
                    taxAmount = invoice.TaxAmount,
                    totalAmount = invoice.TotalAmount,
                    idempotencyKey = $"sales-invoice:{delivery.Id}",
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
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "confirmed",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                new { status = delivery.Status, delivery.Version },
                new
                {
                    status = updatedDelivery.Status,
                    updatedDelivery.Version,
                    stockPostingId = movement.PostingId,
                    invoiceId = invoice.InvoiceId,
                    orderStatus = updatedOrder.Status,
                }),
            cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "requested",
                "CustomerInvoiceRequest",
                invoiceRequest.Id,
                invoiceRequest.LegalEntityId,
                null,
                new { invoiceRequest.InvoiceNumber, invoiceRequest.TotalAmount, deliveryRequestId = delivery.Id }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, updatedDelivery.Version);
        return Results.Ok(DeliveryRequestQueries.View(updatedDelivery, deliveryLines));
    }
}
