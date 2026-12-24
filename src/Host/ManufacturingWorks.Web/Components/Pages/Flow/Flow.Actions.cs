using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
    private async Task<ApiProblem?> PostSalesMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        switch (move.Action)
        {
            case FlowAction.Confirm:
                var confirmed = await Api.PostAsync<SalesOrder>(
                    $"sales-orders/{card.Id}/confirm",
                    new { overrideReason = reason },
                    ifMatch: card.Version);

                if (!confirmed.Ok || confirmed.Value is null)
                {
                    return confirmed.Problem;
                }

                Replace(_salesOrders, confirmed.Value, order => order.Id);
                return null;

            case FlowAction.Reserve:
                var body = await Chains.ReserveAsync(card.Id, CancellationToken.None);

                if (body.Problem is not null)
                {
                    return body.Problem;
                }

                var reserved = await Api.PostAsync<SalesOrder>(
                    $"sales-orders/{card.Id}/reserve",
                    body.Body,
                    ifMatch: card.Version);

                if (!reserved.Ok || reserved.Value is null)
                {
                    return reserved.Problem;
                }

                Replace(_salesOrders, reserved.Value, order => order.Id);
                return null;

            case FlowAction.Cancel:
                var cancelled = await Api.PostAsync<SalesOrder>(
                    $"sales-orders/{card.Id}/cancel",
                    new { reason },
                    ifMatch: card.Version);

                if (!cancelled.Ok || cancelled.Value is null)
                {
                    return cancelled.Problem;
                }

                Replace(_salesOrders, cancelled.Value, order => order.Id);
                return null;

            default:
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", UiText.T("That action does not apply to a sales order."), 400, new Dictionary<string, string>());
        }
    }

    private async Task<ApiProblem?> PostProcurementMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        switch (move.Action)
        {
            case FlowAction.Submit:
                var submitted = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/submit",
                    idempotencyKey: NewKey("purchase_order_submit"),
                    ifMatch: card.Version);

                if (!submitted.Ok || submitted.Value is null)
                {
                    return submitted.Problem;
                }

                Replace(_purchaseOrders, submitted.Value, order => order.Id);
                return null;

            case FlowAction.Reject:
                var rejected = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/reject",
                    new { reason },
                    idempotencyKey: NewKey("purchase_order_reject"),
                    ifMatch: card.Version);

                if (!rejected.Ok || rejected.Value is null)
                {
                    return rejected.Problem;
                }

                Replace(_purchaseOrders, rejected.Value, order => order.Id);
                return null;

            case FlowAction.Issue:
                var issued = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/issue",
                    idempotencyKey: NewKey("purchase_order_issue"),
                    ifMatch: card.Version);

                if (!issued.Ok || issued.Value is null)
                {
                    return issued.Problem;
                }

                Replace(_purchaseOrders, issued.Value, order => order.Id);
                return null;

            case FlowAction.Close:
                var closed = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/close",
                    idempotencyKey: NewKey("purchase_order_close"),
                    ifMatch: card.Version);

                if (!closed.Ok || closed.Value is null)
                {
                    return closed.Problem;
                }

                Replace(_purchaseOrders, closed.Value, order => order.Id);
                return null;

            case FlowAction.Cancel:
                var cancelled = await Api.PostAsync<PurchaseOrder>(
                    $"purchase-orders/{card.Id}/cancel",
                    idempotencyKey: NewKey("purchase_order_cancel"),
                    ifMatch: card.Version);

                if (!cancelled.Ok || cancelled.Value is null)
                {
                    return cancelled.Problem;
                }

                Replace(_purchaseOrders, cancelled.Value, order => order.Id);
                return null;

            default:
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", UiText.T("That action does not apply to a purchase order."), 400, new Dictionary<string, string>());
        }
    }

    private async Task<ApiProblem?> PostProductionMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        switch (move.Action)
        {
            case FlowAction.Release:
                var released = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/release",
                    idempotencyKey: NewKey("production_release"),
                    ifMatch: card.Version);

                if (!released.Ok || released.Value is null)
                {
                    return released.Problem;
                }

                Replace(_productionOrders, released.Value, order => order.Id);
                return null;

            case FlowAction.Close:
                var closed = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/close",
                    idempotencyKey: NewKey("production_close"),
                    ifMatch: card.Version);

                if (!closed.Ok || closed.Value is null)
                {
                    return closed.Problem;
                }

                Replace(_productionOrders, closed.Value, order => order.Id);
                return null;

            case FlowAction.Complete:
                var completed = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/complete",
                    idempotencyKey: NewKey("production_complete"),
                    ifMatch: card.Version);

                if (!completed.Ok || completed.Value is null)
                {
                    return completed.Problem;
                }

                Replace(_productionOrders, completed.Value, order => order.Id);
                return null;

            case FlowAction.Cancel:
                var cancelled = await Api.PostAsync<ProductionOrder>(
                    $"production-orders/{card.Id}/cancel",
                    new { reason },
                    idempotencyKey: NewKey("production_cancel"),
                    ifMatch: card.Version);

                if (!cancelled.Ok || cancelled.Value is null)
                {
                    return cancelled.Problem;
                }

                Replace(_productionOrders, cancelled.Value, order => order.Id);
                return null;

            default:
                return new ApiProblem("FLOW_MOVE_UNSUPPORTED", UiText.T("That action does not apply to a production order."), 400, new Dictionary<string, string>());
        }
    }

    private static void Replace<T>(List<T> list, T value, Func<T, Guid> key)
    {
        var index = list.FindIndex(candidate => key(candidate) == key(value));

        if (index >= 0)
        {
            list[index] = value;
        }
        else
        {
            list.Add(value);
        }
    }

}
