using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
    private async Task OpenChainAsync(FlowCard card)
    {
        _openMenuKey = null;
        await CloseFlowMenusAsync();

        var plan = card.Kind switch
        {
            FlowKind.Procurement => _purchaseOrders.FirstOrDefault(order => order.Id == card.Id) is { } purchase
                ? Chains.PlanReceive(purchase)
                : null,
            FlowKind.Manufacturing => _productionOrders.FirstOrDefault(order => order.Id == card.Id) is { } production
                ? Chains.PlanProduction(production)
                : null,
            _ => _salesOrders.FirstOrDefault(order => order.Id == card.Id) is { } sales
                ? Chains.PlanSales(sales)
                : null
        };

        if (plan is null)
        {
            return;
        }

        _chainCard = card;
        _chainPlan = plan;
        _chainProgress = [];
        _chainResult = null;
    }

    private void CloseChain()
    {
        _chainCard = null;
        _chainPlan = null;
        _chainProgress = [];
        _chainResult = null;
    }

    private async Task ReportChainStepAsync(ChainStepResult step)
    {
        _chainProgress = _chainProgress.Any(result => string.Equals(result.Key, step.Key, StringComparison.Ordinal))
            ? _chainProgress.Select(result => string.Equals(result.Key, step.Key, StringComparison.Ordinal) ? step : result).ToArray()
            : [.. _chainProgress, step];

        if (step.State == ChainStepState.Done)
        {
            await LoadBoardAsync();
        }

        await InvokeAsync(StateHasChanged);
    }

    private async Task ConfirmChainAsync()
    {
        if (_chainCard is not { } card || _chainBusy)
        {
            return;
        }

        _chainBusy = true;
        _chainResult = null;
        _chainToken?.Cancel();
        _chainToken = new CancellationTokenSource();
        var token = _chainToken.Token;

        try
        {
            var result = card.Kind switch
            {
                FlowKind.Procurement => await ConfirmProcurementChainAsync(card, token),
                FlowKind.Manufacturing => await ConfirmProductionChainAsync(card, token),
                _ => await ConfirmSalesChainAsync(card, token)
            };

            if (result is null)
            {
                CloseChain();
                await LoadBoardAsync();
                return;
            }

            if (result.Ok)
            {
                CloseChain();
                await LoadBoardAsync();
                ShowToast(result.Summary, null);
                return;
            }

            _chainResult = result;
            await LoadBoardAsync();

            if (result.Problem is { } problem
                && card.Kind == FlowKind.Sales
                && string.Equals(problem.Code, "SALES_CREDIT_BLOCKED", StringComparison.Ordinal))
            {
                CloseChain();
                var fresh = AllCards.FirstOrDefault(candidate => candidate.Kind == card.Kind && candidate.Id == card.Id) ?? card;
                OpenCreditDialog(fresh, new FlowMove("confirmed", UiText.T("Confirm order"), FlowAction.Confirm), problem);
            }
        }
        finally
        {
            _chainBusy = false;
        }
    }

    private async Task<ChainResult?> ConfirmProcurementChainAsync(FlowCard card, CancellationToken token)
    {
        return _purchaseOrders.FirstOrDefault(candidate => candidate.Id == card.Id) is { } order
            ? await Chains.ReceivePurchaseAsync(order, ReportChainStepAsync, token)
            : null;
    }

    private async Task<ChainResult?> ConfirmProductionChainAsync(FlowCard card, CancellationToken token)
    {
        return _productionOrders.FirstOrDefault(candidate => candidate.Id == card.Id) is { } order
            ? await Chains.RunProductionAsync(order, ReportChainStepAsync, token)
            : null;
    }

    private async Task<ChainResult?> ConfirmSalesChainAsync(FlowCard card, CancellationToken token)
    {
        return _salesOrders.FirstOrDefault(candidate => candidate.Id == card.Id) is { } order
            ? await Chains.FulfilSalesAsync(order, ReportChainStepAsync, token)
            : null;
    }

}
