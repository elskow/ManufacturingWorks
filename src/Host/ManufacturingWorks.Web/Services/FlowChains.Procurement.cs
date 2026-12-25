namespace ManufacturingWorks.Web.Services;

public sealed partial class FlowChains
{
    public ChainPlan PlanReceive(PurchaseOrder order)
    {
        var steps = new List<ChainStep>();
        var issues = WorkflowCatalog.ProcurementInIssueStep(order.Status);

        if (issues)
            steps.Add(new ChainStep(
                IssueKey,
                UiText.T("Submit, approve, and issue the order"),
                UiText.T("Submits for approval, approves when required, and issues it to the supplier."),
                ["procurement.order.approve", "procurement.order.manage"]));

        if (order.Lines.Any(line => line.RemainingQuantity.Amount > 0))
            steps.Add(new ChainStep(
                ReceiveKey,
                UiText.T("Receive every remaining line"),
                UiText.T("Posts one goods receipt for the outstanding quantity."),
                ["procurement.receipt.post"]));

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
            issues
                ? UiText.T("Issue and receive {0}", order.DocumentNumber)
                : UiText.T("Receive {0}", order.DocumentNumber),
            issues
                ? UiText.T(
                    "Issues the order to the supplier, receives what it still owes, and closes it when nothing is outstanding. Quality is never passed for you.")
                : UiText.T(
                    "Receives what the supplier still owes and closes the order when nothing is outstanding. Quality is never passed for you."),
            issues ? UiText.T("Issue & receive") : UiText.T("Receive all"),
            steps,
            PermissionsOf(steps));
    }

    public bool CanRunPurchaseChain(PurchaseOrder order)
    {
        if (order.CreatedBy == session.UserId
            && WorkflowCatalog.ProcurementSubmittedOrPendingApproval(order.Status))
            return false;

        var actionable = WorkflowCatalog.ProcurementInIssueStep(order.Status)
                         || (WorkflowCatalog.ProcurementCanReceive(order.Status)
                             && order.Lines.Any(line => line.RemainingQuantity.Amount > 0));

        return actionable && CanRun(PlanReceive(order));
    }

    public async Task<ChainResult> ReceivePurchaseAsync(PurchaseOrder order, Func<ChainStepResult, Task> progress,
        CancellationToken cancellationToken)
    {
        var log = new StepLog(progress);

        var (po, problem) = await ReadAsync<PurchaseOrder>($"purchase-orders/{order.Id}", cancellationToken);

        if (po is null) return await StopAsync(log, ReceiveKey, problem);

        if (WorkflowCatalog.ProcurementInIssueStep(po.Status))
        {
            await log.RunningAsync(IssueKey);

            if (WorkflowCatalog.ProcurementSubmitted(po.Status))
            {
                if (!CanManagePurchaseOrders)
                    return await StopAsync(log, IssueKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        UiText.T("A buyer has to submit this order before it can be received."),
                        403));

                var submitted = await api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{po.Id}/submit",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!submitted.Ok || submitted.Value is null) return await StopAsync(log, IssueKey, submitted.Problem);

                po = submitted.Value;
            }

            if (WorkflowCatalog.ProcurementPendingApproval(po.Status))
            {
                if (po.CreatedBy == session.UserId)
                    return await StopAsync(log, IssueKey, Problem(
                        "WORKFLOW_SELF_APPROVAL_FORBIDDEN",
                        UiText.T("Another approver must approve this order before it can be issued and received."),
                        403));

                if (!CanApprovePurchaseOrders)
                    return await StopAsync(log, IssueKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        UiText.T("An approver has to approve this order before it can be issued and received."),
                        403));

                var approved = await api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{po.Id}/approve",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!approved.Ok || approved.Value is null) return await StopAsync(log, IssueKey, approved.Problem);

                po = approved.Value;
            }

            if (WorkflowCatalog.ProcurementApproved(po.Status))
            {
                if (!CanManagePurchaseOrders)
                    return await StopAsync(log, IssueKey, Problem(
                        "FLOW_PERMISSION_DENIED",
                        UiText.T("A buyer has to issue this order before it can be received."),
                        403));

                var issued = await api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{po.Id}/issue",
                    ifMatch: po.Version,
                    cancellationToken: cancellationToken);

                if (!issued.Ok || issued.Value is null) return await StopAsync(log, IssueKey, issued.Problem);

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
                return await StopAsync(log, ReceiveKey, Problem(
                    "FLOW_PERMISSION_DENIED",
                    UiText.T("Posting a goods receipt requires a user with procurement.receipt.post."),
                    403));

            await log.RunningAsync(ReceiveKey);

            var warehouse = await EntityWarehouseAsync(po.LegalEntityId, cancellationToken);

            if (warehouse is not { } target)
                return await StopAsync(log, ReceiveKey, Problem(
                    "FLOW_WAREHOUSE_MISSING",
                    UiText.T("No active warehouse with a default location exists for this legal entity."),
                    422));

            itemsById = await LoadItemsAsync(cancellationToken);
            var lines = new List<object>();

            foreach (var line in outstanding)
            {
                var item = itemsById.GetValueOrDefault(line.ItemId);

                if (item is null)
                    return await StopAsync(log, ReceiveKey, Problem(
                        "FLOW_ITEM_MISSING",
                        UiText.T("Line {0} points at an item that can no longer be read.", line.LineNumber),
                        422));

                if (item.TrackingPolicy == "serial")
                    return await StopAsync(log, ReceiveKey, Problem(
                        "FLOW_SERIALS_REQUIRED",
                        UiText.T("Open the receive sheet; serials for {0} need one code per unit.", item.Name),
                        422));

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
                $"flow:receive:{po.Id}:{po.Version}",
                cancellationToken: cancellationToken);

            if (!receipt.Ok || receipt.Value is null) return await StopAsync(log, ReceiveKey, receipt.Problem);

            receiptNumber = receipt.Value.Number;

            await log.DoneAsync(ReceiveKey, lines.Count == 1
                ? UiText.T("{0} posted {1} line.", receiptNumber, lines.Count)
                : UiText.T("{0} posted {1} lines.", receiptNumber, lines.Count));
        }

        await log.RunningAsync(QualityKey);

        if (receivedItems.Count == 0)
            receivedItems.AddRange(po.Lines.Where(line => line.ReceivedQuantity.Amount > 0)
                .Select(line => line.ItemId));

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

        if (after is null) return await StopAsync(log, CloseKey, afterProblem);

        po = after;

        if (WorkflowCatalog.ProcurementFullyReceived(po.Status))
        {
            if (!CanApprovePurchaseOrders)
            {
                await log.SkippedAsync(CloseKey,
                    UiText.T("Fully received; close it from Procurement with an approver account."));
                return log.Finished(ReceivedSummary(po, receiptNumber, UiText.T("fully received")));
            }

            await log.RunningAsync(CloseKey);

            var closed = await api.PostAsync<PurchaseOrder>(
                $"purchase-orders/{po.Id}/close",
                idempotencyKey: $"flow:close:{po.Id}:{po.Version}",
                ifMatch: po.Version,
                cancellationToken: cancellationToken);

            if (!closed.Ok || closed.Value is null) return await StopAsync(log, CloseKey, closed.Problem);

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

        if (po is null) return await StopAsync(log, InvoiceKey, problem);

        var receivables = po.Lines
            .Where(line => line.ReceivedQuantity.Amount - line.InvoicedQuantity.Amount > 0)
            .ToArray();

        if (receivables.Length == 0)
            return log.Finished(UiText.T("Nothing left to invoice on {0}.", po.DocumentNumber));

        var receipts =
            await api.GetAllAsync<GoodsReceipt>($"goods-receipts?purchaseOrderId={po.Id}", cancellationToken);

        if (!receipts.Ok || receipts.Value is null) return await StopAsync(log, InvoiceKey, receipts.Problem);

        var latest = receipts.Value
            .OrderByDescending(receipt => receipt.ReceivedAt)
            .ThenByDescending(receipt => receipt.CreatedAt)
            .ThenByDescending(receipt => receipt.Id)
            .FirstOrDefault();

        if (latest is null)
            return await StopAsync(log, InvoiceKey, Problem(
                "FLOW_RECEIPT_MISSING",
                UiText.T("No goods receipt exists for {0}, so there is nothing to match an invoice against.",
                    po.DocumentNumber),
                422));

        var itemsById = await LoadItemsAsync(cancellationToken);
        var lines = new List<object>();

        foreach (var line in receivables)
        {
            var item = itemsById.GetValueOrDefault(line.ItemId);

            if (item is null)
                return await StopAsync(log, InvoiceKey, Problem(
                    "FLOW_ITEM_MISSING",
                    UiText.T("Line {0} points at an item that can no longer be read.", line.LineNumber),
                    422));

            var taxCode = await TaxCodeAsync(line.ItemId, po.LegalEntityId, cancellationToken);

            if (string.IsNullOrWhiteSpace(taxCode))
                return await StopAsync(log, InvoiceKey, Problem(
                    "FLOW_TAX_CODE_MISSING",
                    UiText.T("{0} has no default tax code at this legal entity. Set one before invoicing it.",
                        item.Name),
                    422));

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
            $"flow:supplier-invoice:{po.Id}:{latest.Id}",
            cancellationToken: cancellationToken);

        if (!created.Ok || created.Value is null) return await StopAsync(log, InvoiceKey, created.Problem);

        var posted = await api.PostAsync<SupplierInvoice>(
            $"supplier-invoices/{created.Value.Id}/post",
            idempotencyKey: $"flow:supplier-invoice-post:{created.Value.Id}",
            ifMatch: created.Value.Version,
            cancellationToken: cancellationToken);

        if (!posted.Ok || posted.Value is null) return await StopAsync(log, InvoiceKey, posted.Problem);

        await log.DoneAsync(InvoiceKey, UiText.T("{0} posted.", posted.Value.DocumentNumber));

        return log.Finished(UiText.T("{0} posted · {1}", posted.Value.DocumentNumber,
            Display.Money(posted.Value.GrossAmount)));
    }

    public async Task<ChainResult> PaySupplierInvoiceAsync(SupplierInvoice invoice, CancellationToken cancellationToken)
    {
        var log = new StepLog(null);

        var invoices = await api.GetAllAsync<SupplierInvoice>(
            $"supplier-invoices?legalEntityId={invoice.LegalEntityId}&supplierId={invoice.SupplierId}",
            cancellationToken);

        if (!invoices.Ok || invoices.Value is null) return await StopAsync(log, PaymentKey, invoices.Problem);

        var current = invoices.Value.FirstOrDefault(candidate => candidate.Id == invoice.Id);

        if (current is null)
            return await StopAsync(log, PaymentKey, Problem(
                "FLOW_INVOICE_MISSING",
                UiText.T("{0} is no longer on the supplier ledger.", invoice.DocumentNumber),
                404));

        var outstanding = current.OutstandingAmount.AmountValue;

        if (outstanding <= 0)
            return log.Finished(UiText.T("Already settled: {0} has nothing outstanding.", current.DocumentNumber));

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
            $"flow:supplier-payment:{current.Id}",
            cancellationToken: cancellationToken);

        if (!created.Ok || created.Value is null) return await StopAsync(log, PaymentKey, created.Problem);

        var posted = await api.PostAsync<SupplierPayment>(
            $"supplier-payments/{created.Value.Id}/post",
            idempotencyKey: $"flow:supplier-payment-post:{created.Value.Id}",
            ifMatch: created.Value.Version,
            cancellationToken: cancellationToken);

        if (!posted.Ok || posted.Value is null) return await StopAsync(log, PaymentKey, posted.Problem);

        await log.DoneAsync(PaymentKey, UiText.T("{0} posted.", posted.Value.DocumentNumber));

        return log.Finished(
            UiText.T("{0} posted · {1} · {2} settled", posted.Value.DocumentNumber,
                Display.Money(outstanding, current.Currency), current.DocumentNumber));
    }

    private async Task<string?> TaxCodeAsync(Guid itemId, Guid legalEntityId, CancellationToken cancellationToken)
    {
        var settings = await api.GetAsync<ItemCompanySettings>(
            $"items/{itemId}/company-settings/{legalEntityId}",
            cancellationToken);

        return settings.Ok ? settings.Value?.DefaultTaxCode : null;
    }

    private static string ReceivedSummary(PurchaseOrder order, string receiptNumber, string ending)
    {
        var lines = order.Lines.Count((line) => line.ReceivedQuantity.Amount > 0);

        return receiptNumber.Length > 0
            ? UiText.T("{0} received · receipt {1} · {2} lines · {3}", order.DocumentNumber, receiptNumber, lines,
                ending)
            : UiText.T("{0} received · {1} lines · {2}", order.DocumentNumber, lines, ending);
    }
}
