using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
    private FlowCard SalesCard(SalesOrder order)
    {
        var moves = new List<FlowMove>();
        var canDeliverSales = CanDeliverSales;
        var stage = WorkflowCatalog.StageKeyFor(WorkflowCatalog.OrderToCashBoard, order.Status);
        var hasBackorder = order.Lines.Any(line =>
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount > 0);
        var hasReserved = order.Lines.Any(line => line.ReservedQuantity.Amount > 0);
        var canCancel = CanCancelSales
            && WorkflowCatalog.SalesCanCancel(order.Status);

        if (CanConfirmSales && WorkflowCatalog.SalesCanConfirm(order.Status))
        {
            moves.Add(new FlowMove("confirmed", UiText.T("Confirm order"), FlowAction.Confirm));
        }

        if (CanReserveSales
            && hasBackorder
            && WorkflowCatalog.SalesCanReserve(order.Status))
        {
            var reserveTarget = WorkflowCatalog.SalesReserveTarget(order.Status, stage);
            moves.Add(new FlowMove(reserveTarget, UiText.T("Reserve stock"), FlowAction.Reserve));
        }

        if (canDeliverSales
            && hasReserved
            && WorkflowCatalog.SalesCanShip(order.Status))
        {
            moves.Add(new FlowMove("delivered", UiText.T("Ship order"), FlowAction.Ship));
        }

        if (canCancel)
        {
            moves.Add(new FlowMove("ended", UiText.T("Cancel order"), FlowAction.Cancel));
        }

        var totalLines = order.Lines.Count;
        var coveredLines = order.Lines.Count(line =>
            line.ReservedQuantity.Amount + line.DeliveredQuantity.Amount + line.CancelledQuantity.Amount
            >= line.OrderedQuantity.Amount);
        var deliveredLines = order.Lines.Count(line =>
            line.DeliveredQuantity.Amount > 0
            && line.DeliveredQuantity.Amount + line.CancelledQuantity.Amount >= line.OrderedQuantity.Amount);
        var invoicedLines = order.Lines.Count(line =>
            line.InvoicedQuantity.Amount > 0
            && line.InvoicedQuantity.Amount + line.CancelledQuantity.Amount >= line.OrderedQuantity.Amount);
        var (progressLabel, progress) = stage switch
        {
            "delivered" => (UiText.T("{0}/{1} lines delivered", deliveredLines, totalLines), Fraction(deliveredLines, totalLines)),
            "invoiced" => (UiText.T("{0}/{1} lines invoiced", invoicedLines, totalLines), Fraction(invoicedLines, totalLines)),
            _ => (UiText.T("{0}/{1} lines covered", coveredLines, totalLines), Fraction(coveredLines, totalLines))
        };

        return new FlowCard(
            FlowKind.Sales,
            order.Id,
            order.Version,
            order.OrderNumber,
            PartnerName(order.CustomerId),
            UiText.T("Sales order"),
            order.Status,
            stage,
            WorkflowCatalog.ToneOf(stage),
            Display.Money(order.TotalAmount),
            UiText.T("Due {0}", Date(order.RequestedDeliveryDate)),
            order.RequestedDeliveryDate,
            totalLines == 0 ? "" : progressLabel,
            progress,
            $"/sales/orders?entity={order.LegalEntityId}&order={order.Id}",
            moves.Count > 0 ? null : NextHintFor(stage),
            Chains.CanRunSalesChain(order) ? UiText.T("Fulfil order") : null,
            moves);
    }

    private FlowCard PurchaseCard(PurchaseOrder order)
    {
        var moves = new List<FlowMove>();
        var stage = WorkflowCatalog.StageKeyFor(WorkflowCatalog.ProcureToPayBoard, order.Status);
        var selfBlocked = order.CreatedBy == Session.UserId
            && WorkflowCatalog.ProcurementSubmittedOrPendingApproval(order.Status);
        var issued = WorkflowCatalog.ProcurementInIssueStep(order.Status);
        var canCancel = CanCancelProcurement
            && WorkflowCatalog.ProcurementCanCancel(order.Status, CanIssueProcurement);
        var hasOutstanding = order.Lines.Any(line => line.RemainingQuantity.Amount > 0);

        if (CanManageProcurement && WorkflowCatalog.ProcurementCanSubmit(order.Status))
        {
            moves.Add(new FlowMove("approval", UiText.T("Submit order"), FlowAction.Submit));
        }

        if (CanIssueProcurement && issued && !selfBlocked)
        {
            moves.Add(new FlowMove("issued", UiText.T("Issue order"), FlowAction.Issue));
        }

        if (CanRejectProcurement
            && !selfBlocked
            && WorkflowCatalog.ProcurementSubmittedOrPendingApproval(order.Status))
        {
            moves.Add(new FlowMove("draft", UiText.T("Reject order"), FlowAction.Reject));
        }

        if (CanReceiveProcurement
            && WorkflowCatalog.ProcurementCanReceive(order.Status)
            && order.Lines.Any(line => line.RemainingQuantity.Amount > 0))
        {
            moves.Add(new FlowMove("received", UiText.T("Receive goods"), FlowAction.Receive));
        }

        if (CanCloseProcurement && WorkflowCatalog.ProcurementCanClose(order.Status, hasOutstanding))
        {
            moves.Add(new FlowMove("closed", UiText.T("Close order"), FlowAction.Close));
        }

        if (canCancel)
        {
            moves.Add(new FlowMove("ended", UiText.T("Cancel order"), FlowAction.Cancel));
        }

        var totalLines = order.Lines.Count;
        var receivedLines = order.Lines.Count(line =>
            line.ReceivedQuantity.Amount > 0 && line.RemainingQuantity.Amount <= 0);
        var uoms = order.Lines.Select(line => line.Uom).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var orderedTotal = order.Lines.Sum(line => line.OrderedQuantity.Amount);
        var receivedTotal = order.Lines.Sum(line => Math.Min(line.ReceivedQuantity.Amount, line.OrderedQuantity.Amount));
        var singleUom = uoms.Length == 1;
        var progressLabel = totalLines == 0
            ? ""
            : singleUom
                ? UiText.T("{0}/{1} {2} received", Number(receivedTotal), Number(orderedTotal), uoms[0])
                : UiText.T("{0}/{1} lines fully received", receivedLines, totalLines);
        var progress = singleUom
            ? (orderedTotal <= 0 ? 0 : Math.Clamp((double)(receivedTotal / orderedTotal), 0, 1))
            : Fraction(receivedLines, totalLines);

        var chainLabel = Chains.CanRunPurchaseChain(order)
            ? WorkflowCatalog.ProcurementInIssueStep(order.Status)
                ? UiText.T("Issue & receive")
                : UiText.T("Receive all")
            : null;

        var hint = WorkflowCatalog.ProcurementCanSubmit(order.Status)
            ? moves.Count > 0 ? null : UiText.T("Submit the order in Procurement.")
            : selfBlocked
                ? UiText.T("Awaiting another approver to issue.")
                : moves.Count > 0 ? null : NextHintFor(stage);

        return new FlowCard(
            FlowKind.Procurement,
            order.Id,
            order.Version,
            order.DocumentNumber,
            PartnerName(order.SupplierId),
            UiText.T("Purchase order"),
            order.Status,
            stage,
            WorkflowCatalog.ToneOf(stage),
            Display.Money(order.OrderedTotal),
            UiText.T("Promised {0}", Date(order.PromisedDate)),
            order.PromisedDate,
            progressLabel,
            progress,
            $"/procurement/orders?entity={order.LegalEntityId}&order={order.Id}",
            hint,
            chainLabel,
            moves);
    }

    private FlowCard ProductionCard(ProductionOrder order)
    {
        var moves = new List<FlowMove>();

        if (CanReleaseProduction && WorkflowCatalog.ProductionCanRelease(order.Status))
        {
            moves.Add(new FlowMove("released", UiText.T("Release order"), FlowAction.Release));
        }

        if (CanManageProduction
            && WorkflowCatalog.ProductionIsReleased(order.Status))
        {
            moves.Add(new FlowMove("running", UiText.T("Run production"), FlowAction.Run));
        }

        if (CanCompleteProduction && WorkflowCatalog.ProductionIsInProgress(order.Status))
        {
            moves.Add(new FlowMove("completed", UiText.T("Complete order"), FlowAction.Complete));
        }

        if (CanCloseProduction && WorkflowCatalog.ProductionIsCompleted(order.Status))
        {
            moves.Add(new FlowMove("closed", UiText.T("Close order"), FlowAction.Close));
        }

        var executed = order.OutputQuantity.Amount > 0
            || order.MaterialRequirements.Any(material => material.ConsumedQuantity.Amount > 0);

        if (CanCancelProduction && !executed && WorkflowCatalog.ProductionCanCancel(order.Status))
        {
            moves.Add(new FlowMove("ended", UiText.T("Cancel order"), FlowAction.Cancel));
        }

        var planned = order.PlannedQuantity.Amount;
        var output = order.OutputQuantity.Amount;
        var stage = WorkflowCatalog.StageKeyFor(WorkflowCatalog.PlanToProduceBoard, order.Status);
        var hint = WorkflowCatalog.ProductionIsOnHold(order.Status)
            ? UiText.T("This order is on hold. Open Manufacturing to review it.")
            : moves.Count > 0 ? null : NextHintFor(stage);
        var chainLabel = Chains.CanRunProductionChain(order)
            ? UiText.T("Run order")
            : null;

        return new FlowCard(
            FlowKind.Manufacturing,
            order.Id,
            order.Version,
            order.OrderNumber,
            ItemName(order.OutputItemId),
            UiText.T("Production order"),
            order.Status,
            stage,
            WorkflowCatalog.ToneOf(stage),
            Display.Quantity(order.PlannedQuantity),
            UiText.T("Finish {0}", Date(order.PlannedFinish)),
            order.PlannedFinish,
            planned <= 0 ? "" : UiText.T("{0} of {1}", Display.Quantity(order.OutputQuantity), Display.Quantity(order.PlannedQuantity)),
            planned <= 0 ? 0 : Math.Clamp((double)(output / planned), 0, 1),
            $"/manufacturing/orders?entity={order.LegalEntityId}&order={order.Id}",
            hint,
            chainLabel,
            moves);
    }

}
