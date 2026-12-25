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
                UiText.T("Confirm the order"),
                UiText.T("Runs the credit check and fixes the prices."),
                ["sales.order.manage"]));
        }

        if (reservable && (WorkflowCatalog.SalesCanConfirm(order.Status) || hasBackorder))
        {
            steps.Add(new ChainStep(
                ReserveKey,
                UiText.T("Reserve stock"),
                UiText.T("Claims the remaining orderable quantity at each line's warehouse."),
                ["sales.order.manage"]));
        }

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
        {
            steps.Add(new ChainStep(
                InvoiceKey,
                UiText.T("Nothing left to post"),
                UiText.T("This order is already past every step the chain runs."),
                []));
        }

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
            UiText.T("Takes the order from {0} to {1}, posting stock and the receivable as it goes.", Display.Label(order.Status), target),
            UiText.T("Fulfil order"),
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
                UiText.T("Submit, approve, and issue the order"),
                UiText.T("Submits for approval, approves when required, and issues it to the supplier."),
                ["procurement.order.approve", "procurement.order.manage"]));
        }

        if (order.Lines.Any(line => line.RemainingQuantity.Amount > 0))
        {
            steps.Add(new ChainStep(
                ReceiveKey,
                UiText.T("Receive every remaining line"),
                UiText.T("Posts one goods receipt for the outstanding quantity."),
                ["procurement.receipt.post"]));
        }

        steps.Add(new ChainStep(
            QualityKey,
            UiText.T("Check the received stock"),
            UiText.T("Stops when an inspection holds the stock."),
            []));
        steps.Add(new ChainStep(
            CloseKey,
            UiText.T("Close the order"),
            UiText.T("Closes it once nothing is outstanding."),
            ["procurement.order.approve"]));

        return new ChainPlan(
            issues ? UiText.T("Issue and receive {0}", order.DocumentNumber) : UiText.T("Receive {0}", order.DocumentNumber),
            issues
                ? UiText.T("Issues the order to the supplier, receives what it still owes, and closes it when nothing is outstanding. Quality is never passed for you.")
                : UiText.T("Receives what the supplier still owes and closes the order when nothing is outstanding. Quality is never passed for you."),
            issues ? UiText.T("Issue & receive") : UiText.T("Receive all"),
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
                UiText.T("Plan and release the order"),
                UiText.T("Plans a draft order, then releases it with reservations and its revision fixed."),
                releasePermissions));
        }

        var materialPending = order.MaterialRequirements.Any(material =>
            material.RequiredQuantity.Amount > material.ConsumedQuantity.Amount);
        var operationsPending = order.Operations.Any(operation =>
            operation.CompletedQuantity.Amount + operation.RejectedQuantity.Amount == 0);
        var outputPending = order.PlannedQuantity.Amount > order.OutputQuantity.Amount;

        steps.Add(new ChainStep(
            MaterialKey,
            UiText.T("Issue the materials"),
            UiText.T("Takes the remaining component quantity into the order."),
            materialPending ? ["manufacturing.material.request"] : []));
        steps.Add(new ChainStep(
            OperationKey,
            UiText.T("Report every operation"),
            UiText.T("Reports each operation at its planned quantity."),
            operationsPending ? ["manufacturing.progress.record"] : []));
        steps.Add(new ChainStep(
            OutputKey,
            UiText.T("Report the output"),
            UiText.T("Receives the finished quantity into stock."),
            outputPending ? ["manufacturing.consumption.record"] : []));
        steps.Add(new ChainStep(
            QualityKey,
            UiText.T("Check the output"),
            UiText.T("Stops when an inspection holds the output."),
            []));
        steps.Add(new ChainStep(
            CompleteKey,
            UiText.T("Complete the order"),
            UiText.T("Values the order and posts its variance."),
            WorkflowCatalog.ProductionIsCompleted(order.Status) || WorkflowCatalog.ProductionIsClosed(order.Status)
                ? []
                : ["manufacturing.order.complete"]));
        steps.Add(new ChainStep(
            CloseKey,
            UiText.T("Close the order"),
            UiText.T("Closes it so nothing else can post."),
            WorkflowCatalog.ProductionIsClosed(order.Status) ? [] : ["manufacturing.order.close"]));

        return new ChainPlan(
            UiText.T("Run {0}", order.OrderNumber),
            UiText.T("Takes the order from {0} to closed: release, material, operations, output, then closing.", Display.Label(order.Status)),
            UiText.T("Run order"),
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
                    UiText.T("The sales order must be confirmed by a user with sales.order.manage before stock can be reserved."),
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
            {
                return await StopAsync(log, ReserveKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Reserving stock requires a user with sales.order.manage."),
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
                    UiText.T("{0} stays {1}: no stock is available to reserve for its lines.", current.OrderNumber, Display.Label(current.Status)),
                    409));
            }

            await log.DoneAsync(
                ReserveKey,
                UiText.T("{0} of {1} lines now carry stock.", current.Lines.Count(line => line.ReservedQuantity.Amount > 0), current.Lines.Count));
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
            await log.SkippedAsync(DeliverKey, UiText.T("You do not carry delivery access, so the order stops at reserved."));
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
            return log.Finished(UiText.T("{0} {1} · nothing left to ship", current.OrderNumber, Display.Label(current.Status).ToLowerInvariant()));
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
                            uom = line.Uom
                        },
                        lotId = line.LotId,
                        storageLocationId = locationId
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
                        lines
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

        await log.DoneAsync(DeliverKey, deliveries == 1
            ? UiText.T("{0} delivery posted.", deliveries)
            : UiText.T("{0} deliveries posted.", deliveries));

        if (invoices.Count > 0)
        {
            await log.DoneAsync(InvoiceKey, UiText.T("Invoices {0}.", string.Join(", ", invoices)));
        }
        else
        {
            await log.SkippedAsync(InvoiceKey, UiText.T("The delivery posted without an invoice number; retry the invoice request from Sales."));
        }

        var summary = invoices.Count > 0
            ? deliveries == 1
                ? UiText.T("{0} fulfilled · {1} delivery · invoices {2}", current.OrderNumber, deliveries, string.Join(", ", invoices))
                : UiText.T("{0} fulfilled · {1} deliveries · invoices {2}", current.OrderNumber, deliveries, string.Join(", ", invoices))
            : deliveries == 1
                ? UiText.T("{0} fulfilled · {1} delivery", current.OrderNumber, deliveries)
                : UiText.T("{0} fulfilled · {1} deliveries", current.OrderNumber, deliveries);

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
                        UiText.T("A buyer has to submit this order before it can be received."),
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
                        UiText.T("Another approver must approve this order before it can be issued and received."),
                        403));
                }

                if (!CanApprovePurchaseOrders)
                {
                    return await StopAsync(log, IssueKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        UiText.T("An approver has to approve this order before it can be issued and received."),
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
                        UiText.T("A buyer has to issue this order before it can be received."),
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

            await log.DoneAsync(IssueKey, UiText.T("Issued to {0}.", po.DocumentNumber));
        }
        else
        {
            await log.SkippedAsync(IssueKey, UiText.T("The order is already issued."));
        }

        var outstanding = po.Lines.Where(line => line.RemainingQuantity.Amount > 0).ToArray();
        var receiptNumber = "";
        var receivedItems = new List<Guid>();
        Dictionary<Guid, Item>? itemsById = null;

        if (outstanding.Length == 0)
        {
            await log.SkippedAsync(ReceiveKey, UiText.T("Every line is already received."));
        }
        else
        {
            if (!CanReceivePurchaseOrders)
            {
                return await StopAsync(log, ReceiveKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Posting a goods receipt requires a user with procurement.receipt.post."),
                    403));
            }

            await log.RunningAsync(ReceiveKey);

            var warehouse = await EntityWarehouseAsync(po.LegalEntityId, cancellationToken);

            if (warehouse is not { } target)
            {
                return await StopAsync(log, ReceiveKey, Problem(
                    "FLOW_WAREHOUSE_MISSING",
                    UiText.T("No active warehouse with a default location exists for this legal entity."),
                    422));
            }

            itemsById = await LoadItemsAsync(cancellationToken);
            var lines = new List<object>();

            foreach (var line in outstanding)
            {
                var item = itemsById.GetValueOrDefault(line.ItemId);

                if (item is null)
                {
                    return await StopAsync(log, ReceiveKey, Problem(
                        "FLOW_ITEM_MISSING",
                        UiText.T("Line {0} points at an item that can no longer be read.", line.LineNumber),
                        422));
                }

                if (item.TrackingPolicy == "serial")
                {
                    return await StopAsync(log, ReceiveKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        UiText.T("Open the receive sheet; serials for {0} need one code per unit.", item.Name),
                        422));
                }

                lines.Add(new
                {
                    purchaseOrderLineId = line.Id,
                    quantity = new { value = Quantity(line.RemainingQuantity.Amount), uom = line.Uom },
                    storageLocationId = target.LocationId,
                    lotCode = item.TrackingPolicy == "lot" ? $"LOT-{po.DocumentNumber}-{line.LineNumber}" : null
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
                    lines
                },
                idempotencyKey: $"flow:receive:{po.Id}:{po.Version}",
                cancellationToken: cancellationToken);

            if (!receipt.Ok || receipt.Value is null)
            {
                return await StopAsync(log, ReceiveKey, receipt.Problem);
            }

            receiptNumber = receipt.Value.Number;

            await log.DoneAsync(ReceiveKey, lines.Count == 1
                ? UiText.T("{0} posted {1} line.", receiptNumber, lines.Count)
                : UiText.T("{0} posted {1} lines.", receiptNumber, lines.Count));
        }

        await log.RunningAsync(QualityKey);

        if (receivedItems.Count == 0)
        {
            receivedItems.AddRange(po.Lines.Where(line => line.ReceivedQuantity.Amount > 0).Select(line => line.ItemId));
        }

        var held = await HeldItemsAsync(po.LegalEntityId, receivedItems.Distinct(), cancellationToken);

        if (held.Count > 0)
        {
            itemsById ??= await LoadItemsAsync(cancellationToken);
            var name = ItemName(itemsById, held[0]);

            return await StopAsync(log, QualityKey, Problem(
                "FLOW_QUALITY_HOLD",
                UiText.T("Quality inspection required for {0}. Open Quality to record and release it.", name),
                409));
        }

        await log.DoneAsync(QualityKey, UiText.T("No received stock is held."));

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
                await log.SkippedAsync(CloseKey, UiText.T("Fully received; close it from Procurement with an approver account."));
                return log.Finished(ReceivedSummary(po, receiptNumber, UiText.T("fully received")));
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

            await log.DoneAsync(CloseKey, UiText.T("The order is closed."));
            return log.Finished(ReceivedSummary(closed.Value, receiptNumber, UiText.T("closed")));
        }

        var state = WorkflowCatalog.ProcurementPartiallyReceived(po.Status)
            ? UiText.T("partially received; the order stays in Receiving")
            : UiText.T("still {0}", Display.Label(po.Status));

        await log.SkippedAsync(CloseKey, UiText.T("The order is {0}, so it was not closed.", state));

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
            return log.Finished(UiText.T("Nothing left to invoice on {0}.", po.DocumentNumber));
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
                UiText.T("No goods receipt exists for {0}, so there is nothing to match an invoice against.", po.DocumentNumber),
                422));
        }

        var itemsById = await LoadItemsAsync(cancellationToken);
        var lines = new List<object>();

        foreach (var line in receivables)
        {
            var item = itemsById.GetValueOrDefault(line.ItemId);

            if (item is null)
            {
                return await StopAsync(log, InvoiceKey, Problem(
                    "FLOW_ITEM_MISSING",
                    UiText.T("Line {0} points at an item that can no longer be read.", line.LineNumber),
                    422));
            }

            var taxCode = await TaxCodeAsync(line.ItemId, po.LegalEntityId, cancellationToken);

            if (string.IsNullOrWhiteSpace(taxCode))
            {
                return await StopAsync(log, InvoiceKey, Problem(
                    "FLOW_TAX_CODE_MISSING",
                    UiText.T("{0} has no default tax code at this legal entity. Set one before invoicing it.", item.Name),
                    422));
            }

            lines.Add(new
            {
                itemId = line.ItemId,
                quantity = line.ReceivedQuantity.Amount - line.InvoicedQuantity.Amount,
                uom = line.Uom,
                unitPrice = new { amount = Money(line.UnitPrice.AmountValue), currency = po.Currency },
                taxCode,
                accountRole = "gr_ir"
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
                lines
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

        await log.DoneAsync(InvoiceKey, UiText.T("{0} posted.", posted.Value.DocumentNumber));

        return log.Finished(UiText.T("{0} posted · {1}", posted.Value.DocumentNumber, Display.Money(posted.Value.GrossAmount)));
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
                UiText.T("{0} is no longer on the supplier ledger.", invoice.DocumentNumber),
                404));
        }

        var outstanding = current.OutstandingAmount.AmountValue;

        if (outstanding <= 0)
        {
            return log.Finished(UiText.T("Already settled: {0} has nothing outstanding.", current.DocumentNumber));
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
                allocations = new[] { new { supplierInvoiceId = current.Id, amount } }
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

        await log.DoneAsync(PaymentKey, UiText.T("{0} posted.", posted.Value.DocumentNumber));

        return log.Finished(
            UiText.T("{0} posted · {1} · {2} settled", posted.Value.DocumentNumber, Display.Money(outstanding, current.Currency), current.DocumentNumber));
    }

    public async Task<ChainResult> SettleCustomerInvoiceAsync(CustomerInvoice invoice, CancellationToken cancellationToken)
    {
        var log = new StepLog(null);
        var outstanding = invoice.OutstandingAmount.AmountValue;

        if (outstanding <= 0)
        {
            return log.Finished(UiText.T("Already settled: {0} has nothing outstanding.", invoice.DocumentNumber));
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
                allocations = new[] { new { customerInvoiceId = invoice.Id, amount } }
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

        await log.DoneAsync(PaymentKey, UiText.T("{0} posted.", posted.Value.DocumentNumber));

        return log.Finished(
            UiText.T("{0} posted · {1} · {2} settled", posted.Value.DocumentNumber, Display.Money(outstanding, invoice.Currency), invoice.DocumentNumber));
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
                        UiText.T("A planner has to plan this order before it can be released."),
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
                    UiText.T("A release user has to release this order before it can run."),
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

            await log.DoneAsync(ReleaseKey, UiText.T("{0} released on revision {1}.", released.Value.OrderNumber, released.Value.RevisionCode));
            po = released.Value;
        }
        else
        {
            await log.SkippedAsync(ReleaseKey, UiText.T("The order is already released."));
        }

        if (WorkflowCatalog.ProductionIsCompleted(po.Status))
        {
            await log.SkippedAsync(MaterialKey, UiText.T("The order is already completed."));
            await log.SkippedAsync(OperationKey, UiText.T("The order is already completed."));
            await log.SkippedAsync(OutputKey, UiText.T("The order is already completed."));
            await log.SkippedAsync(QualityKey, UiText.T("Completion already read the output stock."));
            await log.SkippedAsync(CompleteKey, UiText.T("The order is already completed."));

            return await CloseProductionAsync(log, po, cancellationToken);
        }

        if (WorkflowCatalog.ProductionIsClosed(po.Status))
        {
            await log.SkippedAsync(MaterialKey, UiText.T("The order is closed."));
            await log.SkippedAsync(OperationKey, UiText.T("The order is closed."));
            await log.SkippedAsync(OutputKey, UiText.T("The order is closed."));
            await log.SkippedAsync(QualityKey, UiText.T("The order is closed."));
            await log.SkippedAsync(CompleteKey, UiText.T("The order is closed."));
            await log.SkippedAsync(CloseKey, UiText.T("The order is already closed."));

            return log.Finished(UiText.T("{0} was already closed", po.OrderNumber));
        }

        Dictionary<Guid, Item>? itemsById = null;

        var shortfall = po.MaterialRequirements
            .Where(material => material.RequiredQuantity.Amount > material.ConsumedQuantity.Amount)
            .ToArray();

        if (shortfall.Length == 0)
        {
            await log.SkippedAsync(MaterialKey, UiText.T("Every component is fully consumed."));
        }
        else
        {
            if (!session.HasPermission("manufacturing.material.request"))
            {
                return await StopAsync(log, MaterialKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Issuing materials requires a user with manufacturing.material.request."),
                    403));
            }

            await log.RunningAsync(MaterialKey);

            itemsById ??= await LoadItemsAsync(cancellationToken);
            var stockBalances = await LoadStockBalancesAsync(
                po.LegalEntityId,
                shortfall.Select(material => material.ItemId).Distinct().ToArray(),
                cancellationToken);
            var lines = new List<object>();
            var consumptionLines = new List<object>();
            var operationSequence = po.Operations.OrderBy(x => x.Sequence).FirstOrDefault()?.Sequence ?? 1;

            foreach (var material in shortfall)
            {
                var item = itemsById.GetValueOrDefault(material.ItemId);

                if (item is null)
                {
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_ITEM_MISSING",
                        UiText.T("Material line {0} points at an item that can no longer be read.", material.LineNumber),
                        422));
                }

                if (item.TrackingPolicy == "serial")
                {
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        UiText.T("Open the Manufacturing page; serials for {0} need one code per unit.", item.Name),
                        422));
                }

                var quantity = material.RequiredQuantity.Amount - material.ConsumedQuantity.Amount;

                var source = SelectAvailableStock(
                    stockBalances,
                    material.ItemId,
                    quantity,
                    item.TrackingPolicy == "lot");

                if (source is null)
                {
                    return await StopAsync(log, MaterialKey, Problem(
                        "FLOW_STOCK_MISSING",
                        UiText.T("{0}: no available stock carries {1}.", item.Name, Display.Quantity(new QuantityValue(Quantity(quantity), material.RequiredQuantity.Uom))),
                        422));
                }

                lines.Add(new
                {
                    materialLineId = material.Id,
                    itemId = material.ItemId,
                    quantity = new { value = Quantity(quantity), uom = material.RequiredQuantity.Uom },
                    warehouseId = source.WarehouseId,
                    storageLocationId = source.StorageLocationId,
                    lotId = source.LotId
                });
                consumptionLines.Add(new
                {
                    materialLineId = material.Id,
                    itemId = material.ItemId,
                    operationSequence,
                    quantity = new { value = Quantity(quantity), uom = material.RequiredQuantity.Uom },
                    warehouseId = source.WarehouseId,
                    storageLocationId = source.StorageLocationId,
                    lotId = source.LotId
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

            await log.DoneAsync(MaterialKey, lines.Count == 1
                ? UiText.T("{0} component issued.", lines.Count)
                : UiText.T("{0} components issued.", lines.Count));
            po = afterConsumption;
        }

        var operations = po.Operations
            .Where(operation => operation.CompletedQuantity.Amount + operation.RejectedQuantity.Amount == 0)
            .OrderBy(operation => operation.Sequence)
            .ToArray();

        if (operations.Length == 0)
        {
            await log.SkippedAsync(OperationKey, UiText.T("Every operation already carries a report."));
        }
        else
        {
            if (!session.HasPermission("manufacturing.progress.record"))
            {
                return await StopAsync(log, OperationKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Reporting operations requires a user with manufacturing.progress.record."),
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
                        completedQuantity = new { value = Quantity(quantity), uom = operation.PlannedQuantity.Uom }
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

            await log.DoneAsync(OperationKey, operations.Length == 1
                ? UiText.T("{0} operation reported.", operations.Length)
                : UiText.T("{0} operations reported.", operations.Length));
        }

        var remainingOutput = po.PlannedQuantity.Amount - po.OutputQuantity.Amount;

        if (remainingOutput <= 0)
        {
            await log.SkippedAsync(OutputKey, UiText.T("The planned output is already booked."));
        }
        else
        {
            if (!session.HasPermission("manufacturing.consumption.record"))
            {
                return await StopAsync(log, OutputKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Reporting output requires a user with manufacturing.consumption.record."),
                    403));
            }

            await log.RunningAsync(OutputKey);

            var warehouse = await EntityWarehouseAsync(po.LegalEntityId, cancellationToken);

            if (warehouse is not { } target)
            {
                return await StopAsync(log, OutputKey, Problem(
                    "FLOW_WAREHOUSE_MISSING",
                    UiText.T("No active warehouse with a default location exists for this legal entity."),
                    422));
            }

            itemsById ??= await LoadItemsAsync(cancellationToken);
            var outputLines = new List<(Guid ItemId, string Uom, decimal Quantity, string? LotCode)>();

            if (po.OutputLines.Count > 0)
            {
                for (var index = 0; index < po.OutputLines.Count; index++)
                {
                    var line = po.OutputLines[index];
                    var outputItem = itemsById.GetValueOrDefault(line.ItemId);

                    if (outputItem is null)
                    {
                        return await StopAsync(log, OutputKey, Problem(
                            "FLOW_ITEM_MISSING",
                            UiText.T("An output item of this order can no longer be read."),
                            422));
                    }

                    if (outputItem.TrackingPolicy == "serial")
                    {
                        return await StopAsync(log, OutputKey, Problem(
                            "FLOW_SERIALS_REQUIRED",
                            UiText.T("Open the Manufacturing page; serial-tracked output for {0} needs one code per unit.", outputItem.Name),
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
                var outputItem = itemsById.GetValueOrDefault(po.OutputItemId);

                if (outputItem is null)
                {
                    return await StopAsync(log, OutputKey, Problem(
                        "FLOW_ITEM_MISSING",
                        UiText.T("The output item of this order can no longer be read."),
                        422));
                }

                if (outputItem.TrackingPolicy == "serial")
                {
                    return await StopAsync(log, OutputKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        UiText.T("Open the Manufacturing page; serial-tracked output needs one code per unit."),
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
                await log.SkippedAsync(OutputKey, UiText.T("No positive planned output lines remain."));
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
                                lotCode = line.LotCode
                            })
                            .ToArray()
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
                    outputLines.Count == 1
                        ? UiText.T("{0} output line received.", outputLines.Count)
                        : UiText.T("{0} output lines received.", outputLines.Count));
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
            itemsById ??= await LoadItemsAsync(cancellationToken);
            var name = ItemName(itemsById, held[0]);

            return await StopAsync(log, QualityKey, Problem(
                "FLOW_QUALITY_HOLD",
                UiText.T("Quality inspection required for {0}. Open Quality to record and release it.", name),
                409));
        }

        await log.DoneAsync(QualityKey, UiText.T("The output is not held."));

        if (!WorkflowCatalog.ProductionCanComplete(po.Status))
        {
            await log.SkippedAsync(CompleteKey, UiText.T("The order is {0}, so it was not completed.", Display.Label(po.Status)));

            return await CloseProductionAsync(log, po, cancellationToken);
        }

        if (!CanCompleteProductionOrders)
        {
            return await StopAsync(log, CompleteKey, Problem(
                "FLOW_PERMISSION_DENIED",
                UiText.T("Completing the order requires a user with manufacturing.order.complete."),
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

        await log.DoneAsync(CompleteKey, UiText.T("The order is completed."));
        po = completed.Value;

        return await CloseProductionAsync(log, po, cancellationToken);
    }

    public async Task<(object? Body, ApiProblem? Problem)> ReserveAsync(Guid salesOrderId, CancellationToken cancellationToken)
    {
        var (order, problem) = await ReadAsync<SalesOrder>($"sales-orders/{salesOrderId}", cancellationToken);

        return order is null
            ? (null, problem ?? Problem("FLOW_ORDER_MISSING", UiText.T("The order is no longer available."), 404))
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
        var balances = await LoadStockBalancesAsync(legalEntityId, [itemId], cancellationToken);

        return SelectAvailableStock(balances, itemId, quantity, requiresLot);
    }

    private async Task<ChainResult> CloseProductionAsync(StepLog log, ProductionOrder order, CancellationToken cancellationToken)
    {
        if (WorkflowCatalog.ProductionIsClosed(order.Status))
        {
            await log.SkippedAsync(CloseKey, UiText.T("The order is already closed."));
            return log.Finished(UiText.T("{0} was already closed", order.OrderNumber));
        }

        if (!WorkflowCatalog.ProductionIsCompleted(order.Status))
        {
            await log.SkippedAsync(CloseKey, UiText.T("The order is {0}, so it was not closed.", Display.Label(order.Status)));
            return log.Finished(UiText.T("{0} left {1}", order.OrderNumber, Display.Label(order.Status).ToLowerInvariant()));
        }

        if (!CanCloseProductionOrders)
        {
            return await StopAsync(log, CloseKey, Problem(
                "FLOW_PERMISSION_DENIED",
                UiText.T("Closing the order requires a user with manufacturing.order.close."),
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

        await log.DoneAsync(CloseKey, UiText.T("The order is closed."));

        return log.Finished(UiText.T("{0} run · closed", closed.Value.OrderNumber));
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
        var needed = itemIds.Distinct().ToArray();

        if (needed.Length == 0)
        {
            return [];
        }

        var neededSet = needed.ToHashSet();
        var balances = await LoadStockBalancesAsync(legalEntityId, neededSet, cancellationToken);
        var heldSet = balances
            .Where(balance => neededSet.Contains(balance.ItemId)
                && string.Equals(balance.StockStatus, "quality_hold", StringComparison.Ordinal)
                && balance.Quantity.Amount > 0)
            .Select(balance => balance.ItemId)
            .ToHashSet();

        return needed.Where(heldSet.Contains).ToList();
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

    private async Task<Dictionary<Guid, Item>> LoadItemsAsync(CancellationToken cancellationToken)
    {
        var items = await api.GetAllAsync<Item>("items", cancellationToken);

        return items.Ok && items.Value is not null
            ? items.Value.ToDictionary(item => item.Id)
            : [];
    }

    private static string ItemName(IReadOnlyDictionary<Guid, Item> itemsById, Guid itemId) =>
        itemsById.TryGetValue(itemId, out var item) ? item.Name : UiText.T("the received item");

    private async Task<IReadOnlyList<StockBalanceRow>> LoadStockBalancesAsync(
        Guid legalEntityId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var path = itemIds.Count == 1
            ? $"stock-balances?legalEntityId={legalEntityId}&itemId={itemIds.First()}"
            : $"stock-balances?legalEntityId={legalEntityId}";
        var balances = await api.GetAllAsync<StockBalanceRow>(path, cancellationToken);

        return balances.Ok && balances.Value is not null ? balances.Value : [];
    }

    private static StockSource? SelectAvailableStock(
        IEnumerable<StockBalanceRow> balances,
        Guid itemId,
        decimal quantity,
        bool requiresLot)
    {
        var candidate = balances
            .Where(balance => balance.ItemId == itemId)
            .Where(balance => string.Equals(balance.StockStatus, "available", StringComparison.Ordinal))
            .Where(balance => balance.Quantity.Amount >= quantity)
            .Where(balance => !requiresLot || balance.LotId is not null)
            .OrderByDescending(balance => balance.Quantity.Amount)
            .FirstOrDefault();

        return candidate is null
            ? null
            : new StockSource(candidate.LotId, candidate.WarehouseId, candidate.StorageLocationId);
    }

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
            : (null, result.Problem ?? Problem("FLOW_READ_FAILED", UiText.T("Reading {0} returned nothing.", path), 0));
    }

    private static async Task<ChainResult> StopAsync(StepLog log, string key, ApiProblem? problem)
    {
        var resolved = problem
            ?? Problem("FLOW_STEP_FAILED", UiText.T("The step did not complete and the service returned no reason."), 0);

        await log.FailedAsync(key, resolved.Detail);
        return log.Stopped(resolved);
    }

    private static ApiProblem MissingLocation(int lineNumber) => new(
        "FLOW_STORAGE_LOCATION_MISSING",
        UiText.T("Line {0} has no storage location and its warehouse has no default. Set a location on the order first.", lineNumber),
        422,
        new Dictionary<string, string> { [StorageLocation] = UiText.T("Required before stock can move.") });

    private static ApiProblem Problem(string code, string detail, int status) =>
        new(code, detail, status, new Dictionary<string, string>());

    private static string ReceivedSummary(PurchaseOrder order, string receiptNumber, string ending)
    {
        var lines = order.Lines.Count((line) => line.ReceivedQuantity.Amount > 0);

        return receiptNumber.Length > 0
            ? UiText.T("{0} received · receipt {1} · {2} lines · {3}", order.DocumentNumber, receiptNumber, lines, ending)
            : UiText.T("{0} received · {1} lines · {2}", order.DocumentNumber, lines, ending);
    }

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
