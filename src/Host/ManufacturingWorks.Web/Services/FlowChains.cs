using System.Globalization;

namespace ManufacturingWorks.Web.Services;

public sealed record ChainStep(string Key, string Label, string Effect, IReadOnlyList<string> Permissions);

public sealed record ChainPlan(string Title, string Summary, string ConfirmLabel, IReadOnlyList<ChainStep> Steps, IReadOnlyList<string> Permissions);

public enum ChainStepState
{
    Pending,
    Running,
    Done,
    Skipped,
    Failed
}

public sealed record ChainStepResult(string Key, ChainStepState State, string? Detail);

public sealed record ChainResult(bool Ok, string Summary, ApiProblem? Problem, IReadOnlyList<ChainStepResult> Progress);

public sealed record StockSource(Guid? LotId, Guid WarehouseId, Guid StorageLocationId);

public sealed class FlowChains(ApiClient api, SessionStore session)
{
    public bool CanManageSalesOrders => session.HasPermission("sales.order.manage");

    public bool CanDeliverSalesOrders => session.HasPermission("sales.delivery.manage");

    public bool CanManagePurchaseOrders => session.HasPermission("procurement.order.manage");

    public bool CanApprovePurchaseOrders => session.HasPermission("procurement.order.approve");

    public bool CanIssuePurchaseOrders => session.HasPermission("procurement.order.approve");

    public bool CanReceivePurchaseOrders => session.HasPermission("procurement.receipt.post");

    public bool CanClosePurchaseOrders => session.HasPermission("procurement.order.approve");

    public bool CanCancelPurchaseOrders => session.HasPermission("procurement.order.manage");

    public bool CanManageProductionOrders => session.HasPermission("manufacturing.order.manage");

    public bool CanReleaseProductionOrders => session.HasPermission("manufacturing.order.release");

    public bool CanCompleteProductionOrders => session.HasPermission("manufacturing.order.complete");

    public bool CanCloseProductionOrders => session.HasPermission("manufacturing.order.close");

    public bool CanCancelProductionOrders => session.HasPermission("manufacturing.order.cancel");

    private const string ConfirmKey = "confirm";
    private const string ReserveKey = "reserve";
    private const string DeliverKey = "deliver";
    private const string InvoiceKey = "invoice";
    private const string IssueKey = "issue";
    private const string ReceiveKey = "receive";
    private const string QualityKey = "quality";
    private const string CloseKey = "close";
    private const string ReleaseKey = "release";
    private const string MaterialKey = "material";
    private const string OperationKey = "operations";
    private const string OutputKey = "output";
    private const string CompleteKey = "complete";
    private const string PaymentKey = "payment";

    private const string StorageLocation = "storageLocationId";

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
        {
            steps.Add(new ChainStep(
                ConfirmKey,
                "Confirm the order",
                "Runs the credit check and fixes the prices.",
                ["sales.order.manage"]));
        }

        if (reservable && (WorkflowCatalog.SalesCanConfirm(order.Status) || hasBackorder))
        {
            steps.Add(new ChainStep(
                ReserveKey,
                "Reserve stock",
                "Claims the remaining orderable quantity at each line's warehouse.",
                ["sales.order.manage"]));
        }

        if (reservable)
        {
            steps.Add(new ChainStep(
                DeliverKey,
                "Deliver and invoice",
                "Posts one delivery per warehouse; its invoice follows from the delivery.",
                ["sales.delivery.manage"]));
            steps.Add(new ChainStep(
                InvoiceKey,
                "Read the invoice number",
                "Takes the invoice the delivery raised.",
                []));
        }

        if (steps.Count == 0)
        {
            steps.Add(new ChainStep(
                InvoiceKey,
                "Nothing left to post",
                "This order is already past every step the chain runs.",
                []));
        }

        var target = order.Status switch
        {
            "completed" => "Completed",
            "invoiced" => "Invoiced",
            "delivered" => "Delivered",
            "cancelled" => "Cancelled",
            "rejected" => "Rejected",
            _ => CanDeliverSalesOrders ? "Invoiced" : "Reserved"
        };

        return new ChainPlan(
            $"Fulfil {order.OrderNumber}",
            $"Takes the order from {Display.Label(order.Status)} to {target}, posting stock and the receivable as it goes.",
            "Fulfil order",
            steps,
            PermissionsOf(steps));
    }

    public ChainPlan PlanReceive(PurchaseOrder order)
    {
        var steps = new List<ChainStep>();
        var issues = WorkflowCatalog.ProcurementInIssueStep(order.Status);

        if (issues)
        {
            steps.Add(new ChainStep(
                IssueKey,
                "Submit, approve, and issue the order",
                "Submits for approval, approves when required, and issues it to the supplier.",
                ["procurement.order.approve", "procurement.order.manage"]));
        }

        if (order.Lines.Any(line => line.RemainingQuantity.Amount > 0))
        {
            steps.Add(new ChainStep(
                ReceiveKey,
                "Receive every remaining line",
                "Posts one goods receipt for the outstanding quantity.",
                ["procurement.receipt.post"]));
        }

        steps.Add(new ChainStep(
            QualityKey,
            "Check the received stock",
            "Stops when an inspection holds the stock.",
            []));
        steps.Add(new ChainStep(
            CloseKey,
            "Close the order",
            "Closes it once nothing is outstanding.",
            ["procurement.order.approve"]));

        return new ChainPlan(
            issues ? $"Issue and receive {order.DocumentNumber}" : $"Receive {order.DocumentNumber}",
            issues
                ? "Issues the order to the supplier, receives what it still owes, and closes it when nothing is outstanding. Quality is never passed for you."
                : "Receives what the supplier still owes and closes the order when nothing is outstanding. Quality is never passed for you.",
            issues ? "Issue & receive" : "Receive all",
            steps,
            PermissionsOf(steps));
    }

    public ChainPlan PlanProduction(ProductionOrder order)
    {
        var steps = new List<ChainStep>();

        if (WorkflowCatalog.ProductionHasReleaseStep(order.Status))
        {
            var releasePermissions = new List<string>();

            if (WorkflowCatalog.ProductionCanPlan(order.Status))
            {
                releasePermissions.Add("manufacturing.order.manage");
            }

            if (WorkflowCatalog.ProductionCanRelease(order.Status))
            {
                releasePermissions.Add("manufacturing.order.release");
            }

            steps.Add(new ChainStep(
                ReleaseKey,
                "Plan and release the order",
                "Plans a draft order, then releases it with reservations and its revision fixed.",
                releasePermissions));
        }

        var materialPending = order.MaterialRequirements.Any(material =>
            material.RequiredQuantity.Amount > material.ConsumedQuantity.Amount);
        var operationsPending = order.Operations.Any(operation =>
            operation.CompletedQuantity.Amount + operation.RejectedQuantity.Amount == 0);
        var outputPending = order.PlannedQuantity.Amount > order.OutputQuantity.Amount;

        steps.Add(new ChainStep(
            MaterialKey,
            "Issue the materials",
            "Takes the remaining component quantity into the order.",
            materialPending ? ["manufacturing.material.request"] : []));
        steps.Add(new ChainStep(
            OperationKey,
            "Report every operation",
            "Reports each operation at its planned quantity.",
            operationsPending ? ["manufacturing.progress.record"] : []));
        steps.Add(new ChainStep(
            OutputKey,
            "Report the output",
            "Receives the finished quantity into stock.",
            outputPending ? ["manufacturing.consumption.record"] : []));
        steps.Add(new ChainStep(
            QualityKey,
            "Check the output",
            "Stops when an inspection holds the output.",
            []));
        steps.Add(new ChainStep(
            CompleteKey,
            "Complete the order",
            "Values the order and posts its variance.",
            WorkflowCatalog.ProductionIsCompleted(order.Status) || WorkflowCatalog.ProductionIsClosed(order.Status)
                ? []
                : ["manufacturing.order.complete"]));
        steps.Add(new ChainStep(
            CloseKey,
            "Close the order",
            "Closes it so nothing else can post.",
            WorkflowCatalog.ProductionIsClosed(order.Status) ? [] : ["manufacturing.order.close"]));

        return new ChainPlan(
            $"Run {order.OrderNumber}",
            $"Takes the order from {Display.Label(order.Status)} to closed: release, material, operations, output, then closing.",
            "Run order",
            steps,
            PermissionsOf(steps));
    }

    public bool CanRun(ChainPlan plan) => plan.Permissions.All(session.HasPermission);

    public bool CanRunSalesChain(SalesOrder order) =>
        WorkflowCatalog.SalesInFulfilmentPlan(order.Status) && CanRun(PlanSales(order));

    public bool CanRunPurchaseChain(PurchaseOrder order)
    {
        if (order.CreatedBy == session.UserId
            && WorkflowCatalog.ProcurementSubmittedOrPendingApproval(order.Status))
        {
            return false;
        }

        var actionable = WorkflowCatalog.ProcurementInIssueStep(order.Status)
            || (WorkflowCatalog.ProcurementCanReceive(order.Status)
                && order.Lines.Any(line => line.RemainingQuantity.Amount > 0));

        return actionable && CanRun(PlanReceive(order));
    }

    public bool CanRunProductionChain(ProductionOrder order) =>
        WorkflowCatalog.ProductionCanRunChain(order.Status) && CanRun(PlanProduction(order));

    private static IReadOnlyList<string> PermissionsOf(IReadOnlyList<ChainStep> steps) =>
        steps.SelectMany(step => step.Permissions).Distinct(StringComparer.Ordinal).ToArray();

    public async Task<ChainResult> FulfilSalesAsync(SalesOrder order, Func<ChainStepResult, Task> progress, CancellationToken cancellationToken)
    {
        var log = new StepLog(progress);

        var (current, problem) = await ReadAsync<SalesOrder>($"sales-orders/{order.Id}", cancellationToken);

        if (current is null)
        {
            return await StopAsync(log, ReserveKey, problem);
        }

        if (WorkflowCatalog.SalesCanConfirm(current.Status))
        {
            if (!CanManageSalesOrders)
            {
                return await StopAsync(log, ConfirmKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    "The sales order must be confirmed by a user with sales.order.manage before stock can be reserved.",
                    403));
            }

            await log.RunningAsync(ConfirmKey);

            var confirmed = await api.PostAsync<SalesOrder>(
                $"sales-orders/{current.Id}/confirm",
                new { overrideReason = (string?)null },
                ifMatch: current.Version,
                cancellationToken: cancellationToken);

            if (!confirmed.Ok || confirmed.Value is null)
            {
                return await StopAsync(log, ConfirmKey, confirmed.Problem);
            }

            await log.DoneAsync(ConfirmKey, $"Confirmed at version {confirmed.Value.Version}.");
            current = confirmed.Value;
        }
        else
        {
            await log.SkippedAsync(ConfirmKey, "The order is already past confirmation.");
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
            {
                return await StopAsync(log, ReserveKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    "Reserving stock requires a user with sales.order.manage.",
                    403));
            }

            await log.RunningAsync(ReserveKey);

            var body = await ReserveBodyAsync(current, cancellationToken);

            if (body.Problem is not null)
            {
                return await StopAsync(log, ReserveKey, body.Problem);
            }

            var reserved = await api.PostAsync<SalesOrder>(
                $"sales-orders/{current.Id}/reserve",
                body.Body,
                ifMatch: current.Version,
                cancellationToken: cancellationToken);

            if (!reserved.Ok || reserved.Value is null)
            {
                return await StopAsync(log, ReserveKey, reserved.Problem);
            }

            current = reserved.Value;

            if (!current.Lines.Any(line => line.ReservedQuantity.Amount > 0))
            {
                return await StopAsync(log, ReserveKey, Problem(
                    "FLOW_STOCK_UNAVAILABLE",
                    $"{current.OrderNumber} stays {Display.Label(current.Status)}: no stock is available to reserve for its lines.",
                    409));
            }

            await log.DoneAsync(
                ReserveKey,
                $"{current.Lines.Count(line => line.ReservedQuantity.Amount > 0)} of {current.Lines.Count} lines now carry stock.");
        }
        else
        {
            await log.SkippedAsync(
                ReserveKey,
                needsStock
                    ? "This order cannot reserve stock in its current status."
                    : "Stock is already reserved for every line.");
        }

        var deliveries = 0;
        var invoices = new List<string>();

        if (!CanDeliverSalesOrders)
        {
            await log.SkippedAsync(DeliverKey, "You do not carry delivery access, so the order stops at reserved.");
            await log.SkippedAsync(InvoiceKey, "No delivery was posted, so no invoice was raised.");
            return log.Finished($"{current.OrderNumber} reserved · no delivery access");
        }

        var warehouses = current.Lines
            .Where(line => line.ReservedQuantity.Amount > 0)
            .Select(line => line.WarehouseId)
            .Distinct()
            .ToArray();

        if (warehouses.Length == 0)
        {
            await log.SkippedAsync(DeliverKey, "Nothing is reserved to ship.");
            await log.SkippedAsync(InvoiceKey, "No delivery was posted, so no invoice was raised.");
            return log.Finished($"{current.OrderNumber} {Display.Label(current.Status).ToLowerInvariant()} · nothing left to ship");
        }

        await log.RunningAsync(DeliverKey);

        var today = await TodayAsync(current.LegalEntityId, cancellationToken);

        foreach (var warehouseId in warehouses)
        {
            var (fresh, freshProblem) = await ReadAsync<SalesOrder>($"sales-orders/{current.Id}", cancellationToken);

            if (fresh is null)
            {
                return await StopAsync(log, DeliverKey, freshProblem);
            }

            var (open, openProblem) = await OpenDeliveryAsync(fresh.Id, warehouseId, cancellationToken);

            if (openProblem is not null)
            {
                return await StopAsync(log, DeliverKey, openProblem);
            }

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

                    if (locationId is null)
                    {
                        return await StopAsync(log, DeliverKey, MissingLocation(line.LineNumber));
                    }

                    lines.Add(new
                    {
                        salesOrderLineId = line.Id,
                        quantity = new
                        {
                            value = Quantity(line.ReservedQuantity.Amount),
                            uom = line.Uom,
                        },
                        lotId = line.LotId,
                        storageLocationId = locationId,
                    });
                }

                if (lines.Count == 0)
                {
                    continue;
                }

                var created = await api.PostAsync<DeliveryRequest>(
                    "delivery-requests",
                    new
                    {
                        salesOrderId = fresh.Id,
                        warehouseId,
                        shipDate = today,
                        lines,
                    },
                    cancellationToken: cancellationToken);

                if (!created.Ok || created.Value is null)
                {
                    return await StopAsync(log, DeliverKey, created.Problem);
                }

                delivery = created.Value;
            }

            if (delivery.Status == "confirmed")
            {
                deliveries++;

                if (delivery.InvoiceNumber is { Length: > 0 } existing)
                {
                    invoices.Add(existing);
                }

                continue;
            }

            var confirmed = await api.PostAsync<DeliveryRequest>(
                $"delivery-requests/{delivery.Id}/confirm",
                idempotencyKey: $"flow:sales-delivery:{current.Id}:{delivery.Id}",
                ifMatch: delivery.Version,
                cancellationToken: cancellationToken);

            if (!confirmed.Ok || confirmed.Value is null)
            {
                return await StopAsync(log, DeliverKey, confirmed.Problem);
            }

            deliveries++;

            if (confirmed.Value.InvoiceNumber is { Length: > 0 } invoice)
            {
                invoices.Add(invoice);
            }
        }

        await log.DoneAsync(DeliverKey, $"{deliveries} {(deliveries == 1 ? "delivery" : "deliveries")} posted.");

        if (invoices.Count > 0)
        {
            await log.DoneAsync(InvoiceKey, $"Invoices {string.Join(", ", invoices)}.");
        }
        else
        {
            await log.SkippedAsync(InvoiceKey, "The delivery posted without an invoice number; retry the invoice request from Sales.");
        }

        var summary = $"{current.OrderNumber} fulfilled · {deliveries} {(deliveries == 1 ? "delivery" : "deliveries")}"
            + (invoices.Count > 0 ? $" · invoices {string.Join(", ", invoices)}" : "");

        return log.Finished(summary);
    }

    public async Task<ChainResult> ReceivePurchaseAsync(PurchaseOrder order, Func<ChainStepResult, Task> progress, CancellationToken cancellationToken)
    {
        var log = new StepLog(progress);

        var (po, problem) = await ReadAsync<PurchaseOrder>($"purchase-orders/{order.Id}", cancellationToken);

        if (po is null)
        {
            return await StopAsync(log, ReceiveKey, problem);
        }

        if (WorkflowCatalog.ProcurementInIssueStep(po.Status))
        {
            await log.RunningAsync(IssueKey);

            if (WorkflowCatalog.ProcurementSubmitted(po.Status))
            {
                if (!CanManagePurchaseOrders)
                {
                    return await StopAsync(log, IssueKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        "A buyer has to submit this order before it can be received.",
                        403));
                }

                var submitted = await api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{po.Id}/submit",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!submitted.Ok || submitted.Value is null)
                {
                    return await StopAsync(log, IssueKey, submitted.Problem);
                }

                po = submitted.Value;
            }

            if (WorkflowCatalog.ProcurementPendingApproval(po.Status))
            {
                if (po.CreatedBy == session.UserId)
                {
                    return await StopAsync(log, IssueKey, Problem(
                        "WORKFLOW_SELF_APPROVAL_FORBIDDEN",
                        "Another approver must approve this order before it can be issued and received.",
                        403));
                }

                if (!CanApprovePurchaseOrders)
                {
                    return await StopAsync(log, IssueKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        "An approver has to approve this order before it can be issued and received.",
                        403));
                }

                var approved = await api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{po.Id}/approve",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!approved.Ok || approved.Value is null)
                {
                    return await StopAsync(log, IssueKey, approved.Problem);
                }

                po = approved.Value;
            }

            if (WorkflowCatalog.ProcurementApproved(po.Status))
            {
                if (!CanManagePurchaseOrders)
                {
                    return await StopAsync(log, IssueKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        "A buyer has to issue this order before it can be received.",
                        403));
                }

                var issued = await api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{po.Id}/issue",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!issued.Ok || issued.Value is null)
                {
                    return await StopAsync(log, IssueKey, issued.Problem);
                }

                po = issued.Value;
            }

            await log.DoneAsync(IssueKey, $"Issued to {po.DocumentNumber}.");
        }
        else
        {
            await log.SkippedAsync(IssueKey, "The order is already issued.");
        }

        var outstanding = po.Lines.Where(line => line.RemainingQuantity.Amount > 0).ToArray();
        var receiptNumber = "";
        var receivedItems = new List<Guid>();

        if (outstanding.Length == 0)
        {
            await log.SkippedAsync(ReceiveKey, "Every line is already received.");
        }
        else
        {
            if (!CanReceivePurchaseOrders)
            {
                return await StopAsync(log, ReceiveKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    "Posting a goods receipt requires a user with procurement.receipt.post.",
                    403));
            }

            await log.RunningAsync(ReceiveKey);

            var warehouse = await EntityWarehouseAsync(po.LegalEntityId, cancellationToken);

            if (warehouse is not { } target)
            {
                return await StopAsync(log, ReceiveKey, Problem(
                    "FLOW_WAREHOUSE_MISSING",
                    "No active warehouse with a default location exists for this legal entity.",
                    422));
            }

            var lines = new List<object>();

            foreach (var line in outstanding)
            {
                var item = await ItemAsync(line.ItemId, cancellationToken);

                if (item is null)
                {
                    return await StopAsync(log, ReceiveKey, Problem(
                        "FLOW_ITEM_MISSING",
                        $"Line {line.LineNumber} points at an item that can no longer be read.",
                        422));
                }

                if (item.TrackingPolicy == "serial")
                {
                    return await StopAsync(log, ReceiveKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        $"Open the receive sheet; serials for {item.Name} need one code per unit.",
                        422));
                }

                lines.Add(new
                {
                    purchaseOrderLineId = line.Id,
                    quantity = new { value = Quantity(line.RemainingQuantity.Amount), uom = line.Uom },
                    storageLocationId = target.LocationId,
                    lotCode = item.TrackingPolicy == "lot" ? $"LOT-{po.DocumentNumber}-{line.LineNumber}" : null,
                });

                receivedItems.Add(line.ItemId);
            }

            var receipt = await api.PostAsync<GoodsReceipt>(
                "goods-receipts",
                new
                {
                    legalEntityId = po.LegalEntityId,
                    purchaseOrderId = po.Id,
                    warehouseId = target.WarehouseId,
                    storageLocationId = target.LocationId,
                    receivedAt = DateTimeOffset.UtcNow,
                    lines,
                },
                idempotencyKey: $"flow:receive:{po.Id}:{po.Version}",
                cancellationToken: cancellationToken);

            if (!receipt.Ok || receipt.Value is null)
            {
                return await StopAsync(log, ReceiveKey, receipt.Problem);
            }

            receiptNumber = receipt.Value.Number;

            await log.DoneAsync(ReceiveKey, $"{receiptNumber} posted {lines.Count} {(lines.Count == 1 ? "line" : "lines")}.");
        }

        await log.RunningAsync(QualityKey);

        if (receivedItems.Count == 0)
        {
            receivedItems.AddRange(po.Lines.Where(line => line.ReceivedQuantity.Amount > 0).Select(line => line.ItemId));
        }

        var held = await HeldItemsAsync(po.LegalEntityId, receivedItems.Distinct(), cancellationToken);

        if (held.Count > 0)
        {
            var name = await ItemNameAsync(held[0], cancellationToken);

            return await StopAsync(log, QualityKey, Problem(
                "FLOW_QUALITY_HOLD",
                $"Quality inspection required for {name}. Open Quality to record and release it.",
                409));
        }

        await log.DoneAsync(QualityKey, "No received stock is held.");

        var (after, afterProblem) = await ReadAsync<PurchaseOrder>($"purchase-orders/{po.Id}", cancellationToken);

        if (after is null)
        {
            return await StopAsync(log, CloseKey, afterProblem);
        }

        po = after;

        if (WorkflowCatalog.ProcurementFullyReceived(po.Status))
        {
            if (!CanApprovePurchaseOrders)
            {
                await log.SkippedAsync(CloseKey, "Fully received; close it from Procurement with an approver account.");
                return log.Finished(ReceivedSummary(po, receiptNumber, "fully received"));
            }

            await log.RunningAsync(CloseKey);

            var closed = await api.PostAsync<PurchaseOrder>(
                $"purchase-orders/{po.Id}/close",
                idempotencyKey: $"flow:close:{po.Id}:{po.Version}",
                ifMatch: po.Version,
                cancellationToken: cancellationToken);

            if (!closed.Ok || closed.Value is null)
            {
                return await StopAsync(log, CloseKey, closed.Problem);
            }

            await log.DoneAsync(CloseKey, "The order is closed.");
            return log.Finished(ReceivedSummary(closed.Value, receiptNumber, "closed"));
        }

        var state = WorkflowCatalog.ProcurementPartiallyReceived(po.Status)
            ? "partially received; the order stays in Receiving"
            : $"still {Display.Label(po.Status)}";

        await log.SkippedAsync(CloseKey, $"The order is {state}, so it was not closed.");

        return log.Finished(ReceivedSummary(po, receiptNumber, state));
    }

    public async Task<ChainResult> InvoicePurchaseAsync(PurchaseOrder order, CancellationToken cancellationToken)
    {
        var log = new StepLog(null);

        var (po, problem) = await ReadAsync<PurchaseOrder>($"purchase-orders/{order.Id}", cancellationToken);

        if (po is null)
        {
            return await StopAsync(log, InvoiceKey, problem);
        }

        var receivables = po.Lines
            .Where(line => line.ReceivedQuantity.Amount - line.InvoicedQuantity.Amount > 0)
            .ToArray();

        if (receivables.Length == 0)
        {
            return log.Finished($"Nothing left to invoice on {po.DocumentNumber}.");
        }

        var receipts = await api.GetAllAsync<GoodsReceipt>($"goods-receipts?purchaseOrderId={po.Id}", cancellationToken);

        if (!receipts.Ok || receipts.Value is null)
        {
            return await StopAsync(log, InvoiceKey, receipts.Problem);
        }

        var latest = receipts.Value
            .OrderByDescending(receipt => receipt.ReceivedAt)
            .ThenByDescending(receipt => receipt.CreatedAt)
            .ThenByDescending(receipt => receipt.Id)
            .FirstOrDefault();

        if (latest is null)
        {
            return await StopAsync(log, InvoiceKey, Problem(
                "FLOW_RECEIPT_MISSING",
                $"No goods receipt exists for {po.DocumentNumber}, so there is nothing to match an invoice against.",
                422));
        }

        var lines = new List<object>();

        foreach (var line in receivables)
        {
            var item = await ItemAsync(line.ItemId, cancellationToken);

            if (item is null)
            {
                return await StopAsync(log, InvoiceKey, Problem(
                    "FLOW_ITEM_MISSING",
                    $"Line {line.LineNumber} points at an item that can no longer be read.",
                    422));
            }

            var taxCode = await TaxCodeAsync(line.ItemId, po.LegalEntityId, cancellationToken);

            if (string.IsNullOrWhiteSpace(taxCode))
            {
                return await StopAsync(log, InvoiceKey, Problem(
                    "FLOW_TAX_CODE_MISSING",
                    $"{item.Name} has no default tax code at this legal entity. Set one before invoicing it.",
                    422));
            }

            lines.Add(new
            {
                itemId = line.ItemId,
                quantity = line.ReceivedQuantity.Amount - line.InvoicedQuantity.Amount,
                uom = line.Uom,
                unitPrice = new { amount = Money(line.UnitPrice.AmountValue), currency = po.Currency },
                taxCode,
                accountRole = "gr_ir",
            });
        }

        var today = await TodayAsync(po.LegalEntityId, cancellationToken);

        await log.RunningAsync(InvoiceKey);

        var created = await api.PostAsync<SupplierInvoice>(
            "supplier-invoices",
            new
            {
                supplierId = po.SupplierId,
                supplierInvoiceNumber = $"SUP-{po.DocumentNumber}",
                legalEntityId = po.LegalEntityId,
                purchaseOrderId = po.Id,
                goodsReceiptId = latest.Id,
                matchReferenceId = latest.Id,
                invoiceDate = today,
                dueDate = today.AddDays(30),
                paymentTerms = string.IsNullOrWhiteSpace(po.PaymentTermsCode) ? "NET30" : po.PaymentTermsCode,
                currency = po.Currency,
                lines,
            },
            idempotencyKey: $"flow:supplier-invoice:{po.Id}:{latest.Id}",
            cancellationToken: cancellationToken);

        if (!created.Ok || created.Value is null)
        {
            return await StopAsync(log, InvoiceKey, created.Problem);
        }

        var posted = await api.PostAsync<SupplierInvoice>(
            $"supplier-invoices/{created.Value.Id}/post",
            idempotencyKey: $"flow:supplier-invoice-post:{created.Value.Id}",
            ifMatch: created.Value.Version,
            cancellationToken: cancellationToken);

        if (!posted.Ok || posted.Value is null)
        {
            return await StopAsync(log, InvoiceKey, posted.Problem);
        }

        await log.DoneAsync(InvoiceKey, $"{posted.Value.DocumentNumber} posted.");

        return log.Finished($"{posted.Value.DocumentNumber} posted · {Display.Money(posted.Value.GrossAmount)}");
    }

    public async Task<ChainResult> PaySupplierInvoiceAsync(SupplierInvoice invoice, CancellationToken cancellationToken)
    {
        var log = new StepLog(null);

        var invoices = await api.GetAllAsync<SupplierInvoice>(
            $"supplier-invoices?legalEntityId={invoice.LegalEntityId}&supplierId={invoice.SupplierId}",
            cancellationToken);

        if (!invoices.Ok || invoices.Value is null)
        {
            return await StopAsync(log, PaymentKey, invoices.Problem);
        }

        var current = invoices.Value.FirstOrDefault(candidate => candidate.Id == invoice.Id);

        if (current is null)
        {
            return await StopAsync(log, PaymentKey, Problem(
                "FLOW_INVOICE_MISSING",
                $"{invoice.DocumentNumber} is no longer on the supplier ledger.",
                404));
        }

        var outstanding = current.OutstandingAmount.AmountValue;

        if (outstanding <= 0)
        {
            return log.Finished($"Already settled: {current.DocumentNumber} has nothing outstanding.");
        }

        var today = await TodayAsync(current.LegalEntityId, cancellationToken);
        var amount = new { amount = Money(outstanding), currency = current.Currency };

        await log.RunningAsync(PaymentKey);

        var created = await api.PostAsync<SupplierPayment>(
            "supplier-payments",
            new
            {
                supplierId = current.SupplierId,
                legalEntityId = current.LegalEntityId,
                bankAccountCode = "1010",
                paymentDate = today,
                currency = current.Currency,
                amount,
                allocations = new[] { new { supplierInvoiceId = current.Id, amount } },
            },
            idempotencyKey: $"flow:supplier-payment:{current.Id}",
            cancellationToken: cancellationToken);

        if (!created.Ok || created.Value is null)
        {
            return await StopAsync(log, PaymentKey, created.Problem);
        }

        var posted = await api.PostAsync<SupplierPayment>(
            $"supplier-payments/{created.Value.Id}/post",
            idempotencyKey: $"flow:supplier-payment-post:{created.Value.Id}",
            ifMatch: created.Value.Version,
            cancellationToken: cancellationToken);

        if (!posted.Ok || posted.Value is null)
        {
            return await StopAsync(log, PaymentKey, posted.Problem);
        }

        await log.DoneAsync(PaymentKey, $"{posted.Value.DocumentNumber} posted.");

        return log.Finished(
            $"{posted.Value.DocumentNumber} posted · {Display.Money(outstanding, current.Currency)} · {current.DocumentNumber} settled");
    }

    public async Task<ChainResult> SettleCustomerInvoiceAsync(CustomerInvoice invoice, CancellationToken cancellationToken)
    {
        var log = new StepLog(null);
        var outstanding = invoice.OutstandingAmount.AmountValue;

        if (outstanding <= 0)
        {
            return log.Finished($"Already settled: {invoice.DocumentNumber} has nothing outstanding.");
        }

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
                allocations = new[] { new { customerInvoiceId = invoice.Id, amount } },
            },
            idempotencyKey: $"flow:customer-receipt:{invoice.Id}",
            cancellationToken: cancellationToken);

        if (!created.Ok || created.Value is null)
        {
            return await StopAsync(log, PaymentKey, created.Problem);
        }

        var posted = await api.PostAsync<CustomerReceipt>(
            $"customer-receipts/{created.Value.Id}/post",
            idempotencyKey: $"flow:customer-receipt-post:{created.Value.Id}",
            ifMatch: created.Value.Version,
            cancellationToken: cancellationToken);

        if (!posted.Ok || posted.Value is null)
        {
            return await StopAsync(log, PaymentKey, posted.Problem);
        }

        await log.DoneAsync(PaymentKey, $"{posted.Value.DocumentNumber} posted.");

        return log.Finished(
            $"{posted.Value.DocumentNumber} posted · {Display.Money(outstanding, invoice.Currency)} · {invoice.DocumentNumber} settled");
    }

    public async Task<ChainResult> RunProductionAsync(ProductionOrder order, Func<ChainStepResult, Task> progress, CancellationToken cancellationToken)
    {
        var log = new StepLog(progress);

        var (po, problem) = await ReadAsync<ProductionOrder>($"production-orders/{order.Id}", cancellationToken);

        if (po is null)
        {
            return await StopAsync(log, ReleaseKey, problem);
        }

        if (WorkflowCatalog.ProductionCanRelease(po.Status))
        {
            await log.RunningAsync(ReleaseKey);

            if (WorkflowCatalog.ProductionCanPlan(po.Status))
            {
                if (!CanManageProductionOrders)
                {
                    return await StopAsync(log, ReleaseKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        "A planner has to plan this order before it can be released.",
                        403));
                }

                var planned = await api.PostAsync<ProductionOrder>(
                    $"production-orders/{po.Id}/plan",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!planned.Ok || planned.Value is null)
                {
                    return await StopAsync(log, ReleaseKey, planned.Problem);
                }

                po = planned.Value;
            }

            if (!CanReleaseProductionOrders)
            {
                return await StopAsync(log, ReleaseKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    "A release user has to release this order before it can run.",
                    403));
            }

            var released = await api.PostAsync<ProductionOrder>(
                $"production-orders/{po.Id}/release",
                ifMatch: po.Version,
                cancellationToken: cancellationToken);

            if (!released.Ok || released.Value is null)
            {
                return await StopAsync(log, ReleaseKey, released.Problem);
            }

            await log.DoneAsync(ReleaseKey, $"{released.Value.OrderNumber} released on revision {released.Value.RevisionCode}.");
            po = released.Value;
        }
        else
        {
            await log.SkippedAsync(ReleaseKey, "The order is already released.");
        }

        if (WorkflowCatalog.ProductionIsCompleted(po.Status))
        {
            await log.SkippedAsync(MaterialKey, "The order is already completed.");
            await log.SkippedAsync(OperationKey, "The order is already completed.");
            await log.SkippedAsync(OutputKey, "The order is already completed.");
            await log.SkippedAsync(QualityKey, "Completion already read the output stock.");
            await log.SkippedAsync(CompleteKey, "The order is already completed.");

            return await CloseProductionAsync(log, po, cancellationToken);
        }

        if (WorkflowCatalog.ProductionIsClosed(po.Status))
        {
            await log.SkippedAsync(MaterialKey, "The order is closed.");
            await log.SkippedAsync(OperationKey, "The order is closed.");
            await log.SkippedAsync(OutputKey, "The order is closed.");
            await log.SkippedAsync(QualityKey, "The order is closed.");
            await log.SkippedAsync(CompleteKey, "The order is closed.");
            await log.SkippedAsync(CloseKey, "The order is already closed.");

            return log.Finished($"{po.OrderNumber} was already closed");
        }

        var shortfall = po.MaterialRequirements
            .Where(material => material.RequiredQuantity.Amount > material.ConsumedQuantity.Amount)
            .ToArray();

        if (shortfall.Length == 0)
        {
            await log.SkippedAsync(MaterialKey, "Every component is fully consumed.");
        }
        else
        {
            if (!session.HasPermission("manufacturing.material.request"))
            {
                return await StopAsync(log, MaterialKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    "Issuing materials requires a user with manufacturing.material.request.",
                    403));
            }

            await log.RunningAsync(MaterialKey);

            var lines = new List<object>();
            var consumptionLines = new List<object>();
            var operationSequence = po.Operations.OrderBy(x => x.Sequence).FirstOrDefault()?.Sequence ?? 1;

            foreach (var material in shortfall)
            {
                var item = await ItemAsync(material.ItemId, cancellationToken);

                if (item is null)
                {
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_ITEM_MISSING",
                        $"Material line {material.LineNumber} points at an item that can no longer be read.",
                        422));
                }

                if (item.TrackingPolicy == "serial")
                {
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        $"Open the Manufacturing page; serials for {item.Name} need one code per unit.",
                        422));
                }

                var quantity = material.RequiredQuantity.Amount - material.ConsumedQuantity.Amount;

                var source = await AvailableStockAsync(
                    po.LegalEntityId,
                    material.ItemId,
                    quantity,
                    item.TrackingPolicy == "lot",
                    cancellationToken);

                if (source is null)
                {
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_STOCK_MISSING",
                        $"{item.Name}: no available stock carries {Display.Quantity(new QuantityValue(Quantity(quantity), material.RequiredQuantity.Uom))}.",
                        422));
                }

                lines.Add(new
                {
                    materialLineId = material.Id,
                    itemId = material.ItemId,
                    quantity = new { value = Quantity(quantity), uom = material.RequiredQuantity.Uom },
                    warehouseId = source.WarehouseId,
                    storageLocationId = source.StorageLocationId,
                    lotId = source.LotId,
                });
                consumptionLines.Add(new
                {
                    materialLineId = material.Id,
                    itemId = material.ItemId,
                    operationSequence,
                    quantity = new { value = Quantity(quantity), uom = material.RequiredQuantity.Uom },
                    warehouseId = source.WarehouseId,
                    storageLocationId = source.StorageLocationId,
                    lotId = source.LotId,
                });
            }

            var issued = await api.PostAsync<ProductionReport>(
                $"production-orders/{po.Id}/material-issue",
                new { lines },
                idempotencyKey: $"flow:production-material:{po.Id}:{po.Version}",
                ifMatch: po.Version,
                cancellationToken: cancellationToken);

            if (!issued.Ok || issued.Value is null)
            {
                return await StopAsync(log, MaterialKey, issued.Problem);
            }

            var (afterIssue, issueProblem) = await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

            if (afterIssue is null)
            {
                return await StopAsync(log, MaterialKey, issueProblem);
            }

            var consumed = await api.PostAsync<ProductionReport>(
                $"production-orders/{po.Id}/report",
                new { consumptions = consumptionLines },
                idempotencyKey: $"flow:production-consumption:{po.Id}:{po.Version}",
                cancellationToken: cancellationToken);

            if (!consumed.Ok)
            {
                return await StopAsync(log, MaterialKey, consumed.Problem);
            }

            var (afterConsumption, consumptionProblem) = await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

            if (afterConsumption is null)
            {
                return await StopAsync(log, MaterialKey, consumptionProblem);
            }

            await log.DoneAsync(MaterialKey, $"{lines.Count} {(lines.Count == 1 ? "component" : "components")} issued.");
            po = afterConsumption;
        }

        var operations = po.Operations
            .Where(operation => operation.CompletedQuantity.Amount + operation.RejectedQuantity.Amount == 0)
            .OrderBy(operation => operation.Sequence)
            .ToArray();

        if (operations.Length == 0)
        {
            await log.SkippedAsync(OperationKey, "Every operation already carries a report.");
        }
        else
        {
            if (!session.HasPermission("manufacturing.progress.record"))
            {
                return await StopAsync(log, OperationKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    "Reporting operations requires a user with manufacturing.progress.record.",
                    403));
            }

            await log.RunningAsync(OperationKey);

            foreach (var operation in operations)
            {
                var quantity = operation.PlannedQuantity.Amount;

                var reported = await api.PostAsync<ProductionReport>(
                    $"production-orders/{po.Id}/report",
                    new
                    {
                        operationSequence = operation.Sequence,
                        startedQuantity = new { value = Quantity(quantity), uom = operation.PlannedQuantity.Uom },
                        completedQuantity = new { value = Quantity(quantity), uom = operation.PlannedQuantity.Uom },
                    },
                    idempotencyKey: $"flow:production-operation:{po.Id}:{operation.Sequence}:{po.Version}",
                    cancellationToken: cancellationToken);

                if (!reported.Ok || reported.Value is null)
                {
                    return await StopAsync(log, OperationKey, reported.Problem);
                }

                var (afterReport, reportProblem) = await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

                if (afterReport is null)
                {
                    return await StopAsync(log, OperationKey, reportProblem);
                }

                po = afterReport;
            }

            await log.DoneAsync(OperationKey, $"{operations.Length} {(operations.Length == 1 ? "operation" : "operations")} reported.");
        }

        var remainingOutput = po.PlannedQuantity.Amount - po.OutputQuantity.Amount;

        if (remainingOutput <= 0)
        {
            await log.SkippedAsync(OutputKey, "The planned output is already booked.");
        }
        else
        {
            if (!session.HasPermission("manufacturing.consumption.record"))
            {
                return await StopAsync(log, OutputKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    "Reporting output requires a user with manufacturing.consumption.record.",
                    403));
            }

            await log.RunningAsync(OutputKey);

            var warehouse = await EntityWarehouseAsync(po.LegalEntityId, cancellationToken);

            if (warehouse is not { } target)
            {
                return await StopAsync(log, OutputKey, Problem(
                    "FLOW_WAREHOUSE_MISSING",
                    "No active warehouse with a default location exists for this legal entity.",
                    422));
            }

            var outputLines = new List<(Guid ItemId, string Uom, decimal Quantity, string? LotCode)>();

            if (po.OutputLines.Count > 0)
            {
                for (var index = 0; index < po.OutputLines.Count; index++)
                {
                    var line = po.OutputLines[index];
                    var outputItem = await ItemAsync(line.ItemId, cancellationToken);

                    if (outputItem is null)
                    {
                        return await StopAsync(log, OutputKey, Problem(
                            "FLOW_ITEM_MISSING",
                            "An output item of this order can no longer be read.",
                            422));
                    }

                    if (outputItem.TrackingPolicy == "serial")
                    {
                        return await StopAsync(log, OutputKey, Problem(
                            "FLOW_SERIALS_REQUIRED",
                            $"Open the Manufacturing page; serial-tracked output for {outputItem.Name} needs one code per unit.",
                            422));
                    }

                    var yieldPercentage = decimal.TryParse(
                        line.PlannedYieldPercentage,
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out var parsedYield)
                        ? parsedYield
                        : 0m;
                    var quantity = decimal.Round(
                        po.PlannedQuantity.Amount * yieldPercentage / 100m,
                        6,
                        MidpointRounding.AwayFromZero);

                    if (quantity <= 0)
                    {
                        continue;
                    }

                    outputLines.Add((
                        line.ItemId,
                        line.Uom,
                        quantity,
                        outputItem.TrackingPolicy == "lot" ? $"{po.OrderNumber}-OUT{(index == 0 ? "" : $"-{index + 1}")}" : null));
                }
            }
            else
            {
                var outputItem = await ItemAsync(po.OutputItemId, cancellationToken);

                if (outputItem is null)
                {
                    return await StopAsync(log, OutputKey, Problem(
                        "FLOW_ITEM_MISSING",
                        "The output item of this order can no longer be read.",
                        422));
                }

                if (outputItem.TrackingPolicy == "serial")
                {
                    return await StopAsync(log, OutputKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        "Open the Manufacturing page; serial-tracked output needs one code per unit.",
                        422));
                }

                outputLines.Add((
                    po.OutputItemId,
                    po.PlannedQuantity.Uom,
                    remainingOutput,
                    outputItem.TrackingPolicy == "lot" ? $"{po.OrderNumber}-OUT" : null));
            }

            if (outputLines.Count == 0)
            {
                await log.SkippedAsync(OutputKey, "No positive planned output lines remain.");
            }
            else
            {
                var reported = await api.PostAsync<ProductionReport>(
                    $"production-orders/{po.Id}/report",
                    new
                    {
                        outputs = outputLines
                            .Select(line => new
                            {
                                itemId = line.ItemId,
                                quantity = new { value = Quantity(line.Quantity), uom = line.Uom },
                                warehouseId = target.WarehouseId,
                                storageLocationId = target.LocationId,
                                lotCode = line.LotCode,
                            })
                            .ToArray(),
                    },
                    idempotencyKey: $"flow:production-output:{po.Id}:{po.Version}",
                    cancellationToken: cancellationToken);

                if (!reported.Ok || reported.Value is null)
                {
                    return await StopAsync(log, OutputKey, reported.Problem);
                }

                var (afterOutput, outputProblem) = await ReadAsync<ProductionOrder>($"production-orders/{po.Id}", cancellationToken);

                if (afterOutput is null)
                {
                    return await StopAsync(log, OutputKey, outputProblem);
                }

                await log.DoneAsync(
                    OutputKey,
                    $"{outputLines.Count} {(outputLines.Count == 1 ? "output line" : "output lines")} received.");
                po = afterOutput;
            }
        }

        await log.RunningAsync(QualityKey);

        var outputItemIds = po.OutputLines.Count > 0
            ? po.OutputLines.Select(line => line.ItemId).Distinct().ToArray()
            : [po.OutputItemId];
        var held = await HeldItemsAsync(po.LegalEntityId, outputItemIds, cancellationToken);

        if (held.Count > 0)
        {
            var name = await ItemNameAsync(held[0], cancellationToken);

            return await StopAsync(log, QualityKey, Problem(
                "FLOW_QUALITY_HOLD",
                $"Quality inspection required for {name}. Open Quality to record and release it.",
                409));
        }

        await log.DoneAsync(QualityKey, "The output is not held.");

        if (!WorkflowCatalog.ProductionCanComplete(po.Status))
        {
            await log.SkippedAsync(CompleteKey, $"The order is {Display.Label(po.Status)}, so it was not completed.");

            return await CloseProductionAsync(log, po, cancellationToken);
        }

        if (!CanCompleteProductionOrders)
        {
            return await StopAsync(log, CompleteKey, Problem(
                "FLOW_PERMISSION_DENIED",
                "Completing the order requires a user with manufacturing.order.complete.",
                403));
        }

        await log.RunningAsync(CompleteKey);

        var completed = await api.PostAsync<ProductionOrder>(
            $"production-orders/{po.Id}/complete",
            idempotencyKey: $"flow:production-complete:{po.Id}:{po.Version}",
            ifMatch: po.Version,
            cancellationToken: cancellationToken);

        if (!completed.Ok || completed.Value is null)
        {
            return await StopAsync(log, CompleteKey, completed.Problem);
        }

        await log.DoneAsync(CompleteKey, "The order is completed.");
        po = completed.Value;

        return await CloseProductionAsync(log, po, cancellationToken);
    }

    public async Task<(object? Body, ApiProblem? Problem)> ReserveAsync(Guid salesOrderId, CancellationToken cancellationToken)
    {
        var (order, problem) = await ReadAsync<SalesOrder>($"sales-orders/{salesOrderId}", cancellationToken);

        return order is null
            ? (null, problem ?? Problem("FLOW_ORDER_MISSING", "The order is no longer available.", 404))
            : await ReserveBodyAsync(order, cancellationToken);
    }

    public async Task<Guid?> DefaultLocationAsync(Guid warehouseId, CancellationToken cancellationToken)
    {
        var locations = await api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations", cancellationToken);

        if (!locations.Ok || locations.Value is null)
        {
            return null;
        }

        return locations.Value.FirstOrDefault(location => location.IsDefault)?.Id
            ?? locations.Value.FirstOrDefault(location => string.Equals(location.Status, "active", StringComparison.Ordinal))?.Id;
    }

    public async Task<StockSource?> AvailableStockAsync(
        Guid legalEntityId,
        Guid itemId,
        decimal quantity,
        bool requiresLot,
        CancellationToken cancellationToken)
    {
        var balances = await api.GetAllAsync<StockBalanceRow>(
            $"stock-balances?legalEntityId={legalEntityId}&itemId={itemId}",
            cancellationToken);

        if (!balances.Ok || balances.Value is null)
        {
            return null;
        }

        var candidate = balances.Value
            .Where(balance => string.Equals(balance.StockStatus, "available", StringComparison.Ordinal))
            .Where(balance => balance.Quantity.Amount >= quantity)
            .Where(balance => !requiresLot || balance.LotId is not null)
            .OrderByDescending(balance => balance.Quantity.Amount)
            .FirstOrDefault();

        if (candidate is null)
        {
            return null;
        }

        return new StockSource(candidate.LotId, candidate.WarehouseId, candidate.StorageLocationId);
    }

    private async Task<ChainResult> CloseProductionAsync(StepLog log, ProductionOrder order, CancellationToken cancellationToken)
    {
        if (WorkflowCatalog.ProductionIsClosed(order.Status))
        {
            await log.SkippedAsync(CloseKey, "The order is already closed.");
            return log.Finished($"{order.OrderNumber} was already closed");
        }

        if (!WorkflowCatalog.ProductionIsCompleted(order.Status))
        {
            await log.SkippedAsync(CloseKey, $"The order is {Display.Label(order.Status)}, so it was not closed.");
            return log.Finished($"{order.OrderNumber} left {Display.Label(order.Status).ToLowerInvariant()}");
        }

        if (!CanCloseProductionOrders)
        {
            return await StopAsync(log, CloseKey, Problem(
                "FLOW_PERMISSION_DENIED",
                "Closing the order requires a user with manufacturing.order.close.",
                403));
        }

        await log.RunningAsync(CloseKey);

        var closed = await api.PostAsync<ProductionOrder>(
            $"production-orders/{order.Id}/close",
            idempotencyKey: $"flow:production-close:{order.Id}",
            ifMatch: order.Version,
            cancellationToken: cancellationToken);

        if (!closed.Ok || closed.Value is null)
        {
            return await StopAsync(log, CloseKey, closed.Problem);
        }

        await log.DoneAsync(CloseKey, "The order is closed.");

        return log.Finished($"{closed.Value.OrderNumber} run · closed");
    }

    private async Task<(object? Body, ApiProblem? Problem)> ReserveBodyAsync(SalesOrder order, CancellationToken cancellationToken)
    {
        var lines = new List<object>();

        foreach (var line in order.Lines)
        {
            var remaining = line.OrderedQuantity.Amount
                - line.ReservedQuantity.Amount
                - line.DeliveredQuantity.Amount
                - line.CancelledQuantity.Amount;

            if (remaining <= 0)
            {
                continue;
            }

            var locationId = line.StorageLocationId ?? await DefaultLocationAsync(line.WarehouseId, cancellationToken);

            if (locationId is null)
            {
                return (null, MissingLocation(line.LineNumber));
            }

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

        if (!open.Ok || open.Value is null)
        {
            return (null, open.Problem);
        }

        return (open.Value.FirstOrDefault(delivery => delivery.WarehouseId == warehouseId), null);
    }

    private async Task<(Guid WarehouseId, Guid LocationId)?> EntityWarehouseAsync(Guid legalEntityId, CancellationToken cancellationToken)
    {
        var warehouses = await api.GetAllAsync<Warehouse>("warehouses", cancellationToken);

        if (!warehouses.Ok || warehouses.Value is null)
        {
            return null;
        }

        foreach (var warehouse in warehouses.Value
            .Where(candidate => candidate.LegalEntityId == legalEntityId)
            .Where(candidate => string.Equals(candidate.Status, "active", StringComparison.Ordinal))
            .OrderBy(candidate => candidate.Code, StringComparer.Ordinal))
        {
            if (warehouse.DefaultStorageLocationId is { } locationId)
            {
                return (warehouse.Id, locationId);
            }

            if (await DefaultLocationAsync(warehouse.Id, cancellationToken) is { } resolved)
            {
                return (warehouse.Id, resolved);
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<Guid>> HeldItemsAsync(Guid legalEntityId, IEnumerable<Guid> itemIds, CancellationToken cancellationToken)
    {
        var held = new List<Guid>();

        foreach (var itemId in itemIds.Distinct())
        {
            var balances = await api.GetAllAsync<StockBalanceRow>(
                $"stock-balances?legalEntityId={legalEntityId}&itemId={itemId}",
                cancellationToken);

            if (!balances.Ok || balances.Value is null)
            {
                continue;
            }

            if (balances.Value.Any(balance =>
                string.Equals(balance.StockStatus, "quality_hold", StringComparison.Ordinal)
                && balance.Quantity.Amount > 0))
            {
                held.Add(itemId);
            }
        }

        return held;
    }

    private async Task<DateOnly> TodayAsync(Guid legalEntityId, CancellationToken cancellationToken)
    {
        var entities = await api.GetAllAsync<LegalEntity>("legal-entities", cancellationToken);

        if (!entities.Ok || entities.Value is null)
        {
            return DateOnly.FromDateTime(DateTime.UtcNow);
        }

        var timeZone = entities.Value.FirstOrDefault(entity => entity.Id == legalEntityId)?.TimeZone;

        if (string.IsNullOrWhiteSpace(timeZone))
        {
            return DateOnly.FromDateTime(DateTime.UtcNow);
        }

        try
        {
            return DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZone)).DateTime);
        }
        catch (TimeZoneNotFoundException)
        {
            return DateOnly.FromDateTime(DateTime.UtcNow);
        }
        catch (InvalidTimeZoneException)
        {
            return DateOnly.FromDateTime(DateTime.UtcNow);
        }
    }

    private async Task<Item?> ItemAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var items = await api.GetAllAsync<Item>("items", cancellationToken);

        return items.Ok && items.Value is not null
            ? items.Value.FirstOrDefault(item => item.Id == itemId)
            : null;
    }

    private async Task<string> ItemNameAsync(Guid itemId, CancellationToken cancellationToken) =>
        await ItemAsync(itemId, cancellationToken) is { } item ? item.Name : "the received item";

    private async Task<string?> TaxCodeAsync(Guid itemId, Guid legalEntityId, CancellationToken cancellationToken)
    {
        var settings = await api.GetAsync<ItemCompanySettings>(
            $"items/{itemId}/company-settings/{legalEntityId}",
            cancellationToken);

        return settings.Ok ? settings.Value?.DefaultTaxCode : null;
    }

    private async Task<(T? Value, ApiProblem? Problem)> ReadAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        var result = await api.GetAsync<T>(path, cancellationToken);

        return result.Ok && result.Value is not null
            ? (result.Value, null)
            : (null, result.Problem ?? Problem("FLOW_READ_FAILED", $"Reading {path} returned nothing.", 0));
    }

    private static async Task<ChainResult> StopAsync(StepLog log, string key, ApiProblem? problem)
    {
        var resolved = problem
            ?? Problem("FLOW_STEP_FAILED", "The step did not complete and the service returned no reason.", 0);

        await log.FailedAsync(key, resolved.Detail);
        return log.Stopped(resolved);
    }

    private static ApiProblem MissingLocation(int lineNumber) => new(
        "FLOW_STORAGE_LOCATION_MISSING",
        $"Line {lineNumber} has no storage location and its warehouse has no default. Set a location on the order first.",
        422,
        new Dictionary<string, string> { [StorageLocation] = "Required before stock can move." });

    private static ApiProblem Problem(string code, string detail, int status) =>
        new(code, detail, status, new Dictionary<string, string>());

    private static string ReceivedSummary(PurchaseOrder order, string receiptNumber, string ending) =>
        $"{order.DocumentNumber} received"
        + (receiptNumber.Length > 0 ? $" · receipt {receiptNumber}" : "")
        + $" · {order.Lines.Count((line) => line.ReceivedQuantity.Amount > 0)} lines · {ending}";

    private static string Money(decimal amount) => amount.ToString("0.0000", CultureInfo.InvariantCulture);

    private static string Quantity(decimal amount) => amount.ToString("0.######", CultureInfo.InvariantCulture);

    private sealed class StepLog(Func<ChainStepResult, Task>? notify)
    {
        private readonly List<ChainStepResult> _results = [];

        public Task RunningAsync(string key) => SetAsync(new ChainStepResult(key, ChainStepState.Running, null));

        public Task DoneAsync(string key, string? detail = null) => SetAsync(new ChainStepResult(key, ChainStepState.Done, detail));

        public Task SkippedAsync(string key, string? detail = null) => SetAsync(new ChainStepResult(key, ChainStepState.Skipped, detail));

        public Task FailedAsync(string key, string? detail = null) => SetAsync(new ChainStepResult(key, ChainStepState.Failed, detail));

        public ChainResult Stopped(ApiProblem problem) => new(false, problem.Detail, problem, _results.ToArray());

        public ChainResult Finished(string summary) => new(true, summary, null, _results.ToArray());

        private async Task SetAsync(ChainStepResult result)
        {
            var index = _results.FindIndex(candidate => string.Equals(candidate.Key, result.Key, StringComparison.Ordinal));

            if (index >= 0)
            {
                _results[index] = result;
            }
            else
            {
                _results.Add(result);
            }

            if (notify is not null)
            {
                await notify(result);
            }
        }
    }
}
