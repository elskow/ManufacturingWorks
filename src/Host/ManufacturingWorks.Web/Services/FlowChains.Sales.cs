namespace ManufacturingWorks.Web.Services;

public sealed partial class FlowChains
{
    public ChainPlan PlanSales(SalesOrder order)
    {
        var steps = new List<ChainStep>();
        var hasBackorder = order.Lines.Any(line =>
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount > 0);
        var reservable = WorkflowCatalog.SalesInFulfilmentPlan(order.Status);

        if (WorkflowCatalog.SalesCanConfirm(order.Status))
            steps.Add(new ChainStep(
                ConfirmKey,
                UiText.T("Confirm the order"),
                UiText.T("Runs the credit check and fixes the prices."),
                ["sales.order.manage"]));

        if (reservable && (WorkflowCatalog.SalesCanConfirm(order.Status) || hasBackorder))
            steps.Add(new ChainStep(
                ReserveKey,
                UiText.T("Reserve stock"),
                UiText.T("Claims the remaining orderable quantity at each line's warehouse."),
                ["sales.order.manage"]));

        if (reservable)
        {
            steps.Add(new ChainStep(
                DeliverKey,
                UiText.T("Deliver and invoice"),
                UiText.T("Posts one delivery per warehouse; its invoice follows from the delivery."),
                ["sales.delivery.manage"]));
            steps.Add(new ChainStep(
                InvoiceKey,
                UiText.T("Read the invoice number"),
                UiText.T("Takes the invoice the delivery raised."),
                []));
        }

        if (steps.Count == 0)
            steps.Add(new ChainStep(
                InvoiceKey,
                UiText.T("Nothing left to post"),
                UiText.T("This order is already past every step the chain runs."),
                []));

        var target = order.Status switch
        {
            "completed" => UiText.T("Completed"),
            "invoiced" => UiText.T("Invoiced"),
            "delivered" => UiText.T("Delivered"),
            "cancelled" => UiText.T("Cancelled"),
            "rejected" => UiText.T("Rejected"),
            _ => CanDeliverSalesOrders ? UiText.T("Invoiced") : UiText.T("Reserved")
        };

        return new ChainPlan(
            UiText.T("Fulfil {0}", order.OrderNumber),
            UiText.T("Takes the order from {0} to {1}, posting stock and the receivable as it goes.",
                Display.Label(order.Status), target),
            UiText.T("Fulfil order"),
            steps,
            PermissionsOf(steps));
    }

    public bool CanRunSalesChain(SalesOrder order)
    {
        return WorkflowCatalog.SalesInFulfilmentPlan(order.Status) && CanRun(PlanSales(order));
    }

    public async Task<ChainResult> FulfilSalesAsync(SalesOrder order, Func<ChainStepResult, Task> progress,
        CancellationToken cancellationToken)
    {
        var log = new StepLog(progress);

        var (current, problem) = await ReadAsync<SalesOrder>($"sales-orders/{order.Id}", cancellationToken);

        if (current is null) return await StopAsync(log, ReserveKey, problem);

        if (WorkflowCatalog.SalesCanConfirm(current.Status))
        {
            if (!CanManageSalesOrders)
                return await StopAsync(log, ConfirmKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T(
                        "The sales order must be confirmed by a user with sales.order.manage before stock can be reserved."),
                    403));

            await log.RunningAsync(ConfirmKey);

            var confirmed = await api.PostAsync<SalesOrder>(
                $"sales-orders/{current.Id}/confirm",
                new { overrideReason = (string?)null },
                ifMatch: current.Version,
                cancellationToken: cancellationToken);

            if (!confirmed.Ok || confirmed.Value is null) return await StopAsync(log, ConfirmKey, confirmed.Problem);

            await log.DoneAsync(ConfirmKey, UiText.T("Confirmed at version {0}.", confirmed.Value.Version));
            current = confirmed.Value;
        }
        else
        {
            await log.SkippedAsync(ConfirmKey, UiText.T("The order is already past confirmation."));
        }

        var needsStock = current.Lines.Any(line =>
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount > 0);

        var reservable = WorkflowCatalog.SalesCanReserve(current.Status);

        if (needsStock && reservable)
        {
            if (!CanManageSalesOrders)
                return await StopAsync(log, ReserveKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Reserving stock requires a user with sales.order.manage."),
                    403));

            await log.RunningAsync(ReserveKey);

            var body = await ReserveBodyAsync(current, cancellationToken);

            if (body.Problem is not null) return await StopAsync(log, ReserveKey, body.Problem);

            var reserved = await api.PostAsync<SalesOrder>(
                $"sales-orders/{current.Id}/reserve",
                body.Body,
                ifMatch: current.Version,
                cancellationToken: cancellationToken);

            if (!reserved.Ok || reserved.Value is null) return await StopAsync(log, ReserveKey, reserved.Problem);

            current = reserved.Value;

            if (!current.Lines.Any(line => line.ReservedQuantity.Amount > 0))
                return await StopAsync(log, ReserveKey, Problem(
                    "FLOW_STOCK_UNAVAILABLE",
                    UiText.T("{0} stays {1}: no stock is available to reserve for its lines.", current.OrderNumber,
                        Display.Label(current.Status)),
                    409));

            await log.DoneAsync(
                ReserveKey,
                UiText.T("{0} of {1} lines now carry stock.",
                    current.Lines.Count(line => line.ReservedQuantity.Amount > 0), current.Lines.Count));
        }
        else
        {
            await log.SkippedAsync(
                ReserveKey,
                needsStock
                    ? UiText.T("This order cannot reserve stock in its current status.")
                    : UiText.T("Stock is already reserved for every line."));
        }

        var deliveries = 0;
        var invoices = new List<string>();

        if (!CanDeliverSalesOrders)
        {
            await log.SkippedAsync(DeliverKey,
                UiText.T("You do not carry delivery access, so the order stops at reserved."));
            await log.SkippedAsync(InvoiceKey, UiText.T("No delivery was posted, so no invoice was raised."));
            return log.Finished(UiText.T("{0} reserved · no delivery access", current.OrderNumber));
        }

        var warehouses = current.Lines
            .Where(line => line.ReservedQuantity.Amount > 0)
            .Select(line => line.WarehouseId)
            .Distinct()
            .ToArray();

        if (warehouses.Length == 0)
        {
            await log.SkippedAsync(DeliverKey, UiText.T("Nothing is reserved to ship."));
            await log.SkippedAsync(InvoiceKey, UiText.T("No delivery was posted, so no invoice was raised."));
            return log.Finished(UiText.T("{0} {1} · nothing left to ship", current.OrderNumber,
                Display.Label(current.Status).ToLowerInvariant()));
        }

        await log.RunningAsync(DeliverKey);

        var today = await TodayAsync(current.LegalEntityId, cancellationToken);

        foreach (var warehouseId in warehouses)
        {
            var (fresh, freshProblem) = await ReadAsync<SalesOrder>($"sales-orders/{current.Id}", cancellationToken);

            if (fresh is null) return await StopAsync(log, DeliverKey, freshProblem);

            var (open, openProblem) = await OpenDeliveryAsync(fresh.Id, warehouseId, cancellationToken);

            if (openProblem is not null) return await StopAsync(log, DeliverKey, openProblem);

            var delivery = open;

            if (delivery is null)
            {
                var lines = new List<object>();

                foreach (var line in fresh.Lines.Where(line =>
                             line.WarehouseId == warehouseId
                             && line.ReservedQuantity.Amount > 0))
                {
                    var locationId = line.StorageLocationId
                                     ?? await DefaultLocationAsync(line.WarehouseId, cancellationToken);

                    if (locationId is null) return await StopAsync(log, DeliverKey, MissingLocation(line.LineNumber));

                    lines.Add(new
                    {
                        salesOrderLineId = line.Id,
                        quantity = new
                        {
                            value = Quantity(line.ReservedQuantity.Amount),
                            uom = line.Uom
                        },
                        lotId = line.LotId,
                        storageLocationId = locationId
                    });
                }

                if (lines.Count == 0) continue;

                var created = await api.PostAsync<DeliveryRequest>(
                    "delivery-requests",
                    new
                    {
                        salesOrderId = fresh.Id,
                        warehouseId,
                        shipDate = today,
                        lines
                    },
                    cancellationToken: cancellationToken);

                if (!created.Ok || created.Value is null) return await StopAsync(log, DeliverKey, created.Problem);

                delivery = created.Value;
            }

            if (delivery.Status == "confirmed")
            {
                deliveries++;

                if (delivery.InvoiceNumber is { Length: > 0 } existing) invoices.Add(existing);

                continue;
            }

            var confirmed = await api.PostAsync<DeliveryRequest>(
                $"delivery-requests/{delivery.Id}/confirm",
                idempotencyKey: $"flow:sales-delivery:{current.Id}:{delivery.Id}",
                ifMatch: delivery.Version,
                cancellationToken: cancellationToken);

            if (!confirmed.Ok || confirmed.Value is null) return await StopAsync(log, DeliverKey, confirmed.Problem);

            deliveries++;

            if (confirmed.Value.InvoiceNumber is { Length: > 0 } invoice) invoices.Add(invoice);
        }

        await log.DoneAsync(DeliverKey, deliveries == 1
            ? UiText.T("{0} delivery posted.", deliveries)
            : UiText.T("{0} deliveries posted.", deliveries));

        if (invoices.Count > 0)
            await log.DoneAsync(InvoiceKey, UiText.T("Invoices {0}.", string.Join(", ", invoices)));
        else
            await log.SkippedAsync(InvoiceKey,
                UiText.T("The delivery posted without an invoice number; retry the invoice request from Sales."));

        var summary = invoices.Count > 0
            ? deliveries == 1
                ? UiText.T("{0} fulfilled · {1} delivery · invoices {2}", current.OrderNumber, deliveries,
                    string.Join(", ", invoices))
                : UiText.T("{0} fulfilled · {1} deliveries · invoices {2}", current.OrderNumber, deliveries,
                    string.Join(", ", invoices))
            : deliveries == 1
                ? UiText.T("{0} fulfilled · {1} delivery", current.OrderNumber, deliveries)
                : UiText.T("{0} fulfilled · {1} deliveries", current.OrderNumber, deliveries);

        return log.Finished(summary);
    }

    public async Task<ChainResult> SettleCustomerInvoiceAsync(CustomerInvoice invoice,
        CancellationToken cancellationToken)
    {
        var log = new StepLog(null);
        var outstanding = invoice.OutstandingAmount.AmountValue;

        if (outstanding <= 0)
            return log.Finished(UiText.T("Already settled: {0} has nothing outstanding.", invoice.DocumentNumber));

        var today = await TodayAsync(invoice.LegalEntityId, cancellationToken);
        var amount = new { amount = Money(outstanding), currency = invoice.Currency };

        await log.RunningAsync(PaymentKey);

        var created = await api.PostAsync<CustomerReceipt>(
            "customer-receipts",
            new
            {
                customerId = invoice.CustomerId,
                legalEntityId = invoice.LegalEntityId,
                bankAccountCode = "1010",
                valueDate = today,
                currency = invoice.Currency,
                amount,
                allocations = new[] { new { customerInvoiceId = invoice.Id, amount } }
            },
            $"flow:customer-receipt:{invoice.Id}",
            cancellationToken: cancellationToken);

        if (!created.Ok || created.Value is null) return await StopAsync(log, PaymentKey, created.Problem);

        var posted = await api.PostAsync<CustomerReceipt>(
            $"customer-receipts/{created.Value.Id}/post",
            idempotencyKey: $"flow:customer-receipt-post:{created.Value.Id}",
            ifMatch: created.Value.Version,
            cancellationToken: cancellationToken);

        if (!posted.Ok || posted.Value is null) return await StopAsync(log, PaymentKey, posted.Problem);

        await log.DoneAsync(PaymentKey, UiText.T("{0} posted.", posted.Value.DocumentNumber));

        return log.Finished(
            UiText.T("{0} posted · {1} · {2} settled", posted.Value.DocumentNumber,
                Display.Money(outstanding, invoice.Currency), invoice.DocumentNumber));
    }

    public async Task<(object? Body, ApiProblem? Problem)> ReserveAsync(Guid salesOrderId,
        CancellationToken cancellationToken)
    {
        var (order, problem) = await ReadAsync<SalesOrder>($"sales-orders/{salesOrderId}", cancellationToken);

        return order is null
            ? (null, problem ?? Problem("FLOW_ORDER_MISSING", UiText.T("The order is no longer available."), 404))
            : await ReserveBodyAsync(order, cancellationToken);
    }

    private async Task<(object? Body, ApiProblem? Problem)> ReserveBodyAsync(SalesOrder order,
        CancellationToken cancellationToken)
    {
        var lines = new List<object>();

        foreach (var line in order.Lines)
        {
            var remaining = line.OrderedQuantity.Amount
                            - line.ReservedQuantity.Amount
                            - line.DeliveredQuantity.Amount
                            - line.CancelledQuantity.Amount;

            if (remaining <= 0) continue;

            var locationId = line.StorageLocationId ?? await DefaultLocationAsync(line.WarehouseId, cancellationToken);

            if (locationId is null) return (null, MissingLocation(line.LineNumber));

            lines.Add(new { salesOrderLineId = line.Id, storageLocationId = locationId });
        }

        return (new { lines }, null);
    }

    private async Task<(DeliveryRequest? Delivery, ApiProblem? Problem)> OpenDeliveryAsync(
        Guid salesOrderId,
        Guid warehouseId,
        CancellationToken cancellationToken)
    {
        var open = await api.GetAllAsync<DeliveryRequest>(
            $"delivery-requests?salesOrderId={salesOrderId}&status=open",
            cancellationToken);

        if (!open.Ok || open.Value is null) return (null, open.Problem);

        return (open.Value.FirstOrDefault(delivery => delivery.WarehouseId == warehouseId), null);
    }

    private static ApiProblem MissingLocation(int lineNumber)
    {
        return new ApiProblem(
            "FLOW_STORAGE_LOCATION_MISSING",
            UiText.T(
                "Line {0} has no storage location and its warehouse has no default. Set a location on the order first.",
                lineNumber),
            422,
            new Dictionary<string, string> { [StorageLocation] = UiText.T("Required before stock can move.") });
    }
}
