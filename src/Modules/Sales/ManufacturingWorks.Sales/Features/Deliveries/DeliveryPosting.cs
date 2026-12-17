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

namespace ManufacturingWorks.Sales;

internal static class DeliveryPosting
{
    internal static async Task<IResult> Confirm(
        Guid deliveryRequestId,
        SalesDbContext database,
        IItemCatalog items,
        ICustomerInvoicing invoicing,
        IStockMovementPostings movements,
        IStockReservations reservations,
        IAuditTrail auditTrail,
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

            context.SetVersionHeader(delivery.Version);
            return Results.Ok(DeliveryRequestQueries.View(delivery, confirmedLines));
        }

        request.RequireVersion(delivery.Version);

        if (delivery.Status != DeliveryRequestStatuses.Open)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot be confirmed.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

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
                RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                $"A sales order in {order.Status} cannot deliver.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var orderLines = await SalesOrderQueries.LockLinesAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);

        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var reservationRows = await SalesReservations.EnsureOpenAsync(database, tenantId, orderLines, cancellationToken);
        var reservationRowsByOrderLine = reservationRows
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var requestedByOrderLine = deliveryLines
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(x => x.Key, x => Amounts.RoundQuantity(x.Sum(y => y.RequestedQuantity)));

        foreach (var (orderLineId, requested) in requestedByOrderLine)
        {
            if (!orderLineById.ContainsKey(orderLineId))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The sales order line does not belong to this sales order.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = orderLineId.ToString() });
            }

            var deliverable = Amounts.RoundQuantity(
                reservationRowsByOrderLine.GetValueOrDefault(orderLineId, []).Sum(x => x.Quantity));

            if (deliverable <= 0)
            {
                throw new Rejection(
                    RejectionCodes.SALES_RESERVATION_MISSING,
                    "Every delivery line requires an open stock reservation.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = orderLineId.ToString() });
            }

            if (requested > deliverable)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_EXCEEDS_RESERVATION,
                    "The delivery quantity exceeds the reserved quantity of the line.",
                    new Dictionary<string, string>
                    {
                        ["salesOrderLineId"] = orderLineId.ToString(),
                        ["reserved"] = deliverable.ToString("0.000000"),
                        ["requested"] = requested.ToString("0.000000"),
                    });
            }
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

        var consumptionPlans = new List<(DeliveryRequestLine Line, SalesOrderLineReservation Row, decimal Quantity, ReservationConsumptionRequest Request)>();

        foreach (var line in deliveryLines)
        {
            var need = Amounts.RoundQuantity(line.RequestedQuantity);

            foreach (var row in reservationRowsByOrderLine.GetValueOrDefault(line.SalesOrderLineId, []))
            {
                if (need <= 0)
                {
                    break;
                }

                var take = Math.Min(need, Amounts.RoundQuantity(row.Quantity));

                if (take <= 0)
                {
                    continue;
                }

                consumptionPlans.Add((
                    line,
                    row,
                    take,
                    new ReservationConsumptionRequest(
                        $"sales-consume:{delivery.Id}:{line.Id}:{row.ReservationId}",
                        row.ReservationId,
                        take)));
                need = Amounts.RoundQuantity(need - take);
            }

            if (need > 0)
            {
                throw new Rejection(
                    RejectionCodes.SALES_RESERVATION_MISSING,
                    "Every delivery line requires an open stock reservation.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = line.SalesOrderLineId.ToString() });
            }
        }

        var consumptions = await reservations.ConsumeMany(
            consumptionPlans.Select(x => x.Request).ToList(),
            cancellationToken);

        for (var index = 0; index < consumptions.Count; index++)
        {
            var plan = consumptionPlans[index];
            var consumption = consumptions[index];

            if (consumption.ConsumedQuantity != Amounts.RoundQuantity(plan.Quantity))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_RESERVATION_EXCEEDS_OPEN,
                    "The reservation did not cover the whole delivered quantity.",
                    new Dictionary<string, string>
                    {
                        ["reservationId"] = plan.Row.ReservationId.ToString(),
                        ["consumed"] = consumption.ConsumedQuantity.ToString("0.000000"),
                        ["requested"] = plan.Quantity.ToString("0.000000"),
                    });
            }
        }

        var remainingByRowId = reservationRows.ToDictionary(
            row => row.Id,
            row => Math.Max(
                0,
                Amounts.RoundQuantity(
                    row.Quantity - consumptionPlans.Where(plan => plan.Row.Id == row.Id).Sum(plan => plan.Quantity))));

        foreach (var row in reservationRows)
        {
            var remaining = remainingByRowId[row.Id];

            if (remaining <= 0)
            {
                database.SalesOrderLineReservations.Remove(row);
            }
            else if (remaining != row.Quantity)
            {
                database.Entry(row).CurrentValues.SetValues(row with { Quantity = remaining });
            }
        }

        var reservedRemainingByOrderLine = reservationRows
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => remainingByRowId[x.Id])));
        var reservationIdByOrderLine = reservationRows
            .Where(x => remainingByRowId[x.Id] > 0)
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).First().ReservationId);

        var invoiceAttempt = await CustomerInvoiceAttempts.RunAsync(
            items,
            invoicing,
            delivery,
            order,
            deliveryLines,
            cancellationToken);
        var invoice = invoiceAttempt.Invoice;
        var invoiceSucceeded = invoice is not null;
        var netFromLines = Amounts.RoundMoney(deliveryLines.Sum(x => x.LineAmount));

        var invoiceRequestId = Guid.NewGuid();

        var invoiceRequest = new CustomerInvoiceRequest
        {
            Id = invoiceRequestId,
            TenantId = tenantId,
            SalesOrderId = order.Id,
            DeliveryRequestId = delivery.Id,
            CustomerId = order.CustomerId,
            LegalEntityId = delivery.LegalEntityId,
            Currency = invoice?.Currency ?? order.Currency,
            NetAmount = invoice is null ? netFromLines : Amounts.RoundMoney(invoice.NetAmount),
            TaxAmount = invoice is null ? 0m : Amounts.RoundMoney(invoice.TaxAmount),
            TotalAmount = invoice is null ? netFromLines : Amounts.RoundMoney(invoice.TotalAmount),
            Status = invoiceSucceeded ? CustomerInvoiceRequestStatuses.Posted : CustomerInvoiceRequestStatuses.Failed,
            RequestedAt = now,
            FailureCode = invoiceSucceeded ? null : invoiceAttempt.FailureCode ?? RejectionCodes.SALES_INVOICE_UNAVAILABLE,
            InvoiceId = invoice?.InvoiceId,
            InvoiceNumber = invoice?.Number,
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
                UnitPrice = Amounts.RoundMoney(SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent)),
                LineAmount = line.LineAmount,
                TaxCode = invoiceAttempt.TaxCodes.TryGetValue(line.ItemId, out var taxCode) ? taxCode : null,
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
            var amount = Amounts.RoundMoney(
                deliveryLines
                    .Where(x => x.SalesOrderLineId == orderLineId)
                    .Sum(x => x.LineAmount));

            var updatedLine = line with
            {
                ReservedQuantity = reservedRemainingByOrderLine.GetValueOrDefault(orderLineId),
                ReservationId = reservationIdByOrderLine.GetValueOrDefault(orderLineId),
                DeliveredQuantity = Amounts.RoundQuantity(line.DeliveredQuantity + requested),
                InvoicedQuantity = invoiceSucceeded
                    ? Amounts.RoundQuantity(line.InvoicedQuantity + requested)
                    : line.InvoicedQuantity,
                InvoicedAmount = invoiceSucceeded
                    ? Amounts.RoundMoney(line.InvoicedAmount + amount)
                    : line.InvoicedAmount,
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
            InvoiceId = invoice?.InvoiceId,
            InvoiceNumber = invoice?.Number,
            UpdatedAt = now,
        };

        database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);
        database.CustomerInvoiceRequests.Add(invoiceRequest);
        database.CustomerInvoiceRequestLines.AddRange(invoiceLines);

        var confirmedEventId = Guid.NewGuid();
        var invoicedEventId = Guid.NewGuid();
        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);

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
                    invoiceId = invoice?.InvoiceId,
                    invoiceNumber = invoice?.Number,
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

        if (invoice is { } issued)
        {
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
                        invoiceId = issued.InvoiceId,
                        invoiceNumber = issued.Number,
                        currency = issued.Currency,
                        netAmount = issued.NetAmount,
                        taxAmount = issued.TaxAmount,
                        totalAmount = issued.TotalAmount,
                        idempotencyKey = invoiceAttempt.IdempotencyKey,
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
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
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
                    invoiceId = invoice?.InvoiceId,
                    orderStatus = updatedOrder.Status,
                }),
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "requested",
                "CustomerInvoiceRequest",
                invoiceRequest.Id,
                invoiceRequest.LegalEntityId,
                null,
                new
                {
                    invoiceRequest.InvoiceNumber,
                    invoiceRequest.TotalAmount,
                    invoiceRequest.Status,
                    invoiceRequest.FailureCode,
                    deliveryRequestId = delivery.Id,
                }),
            cancellationToken);

        context.SetVersionHeader(updatedDelivery.Version);
        return Results.Ok(DeliveryRequestQueries.View(updatedDelivery, deliveryLines));
    }
}
