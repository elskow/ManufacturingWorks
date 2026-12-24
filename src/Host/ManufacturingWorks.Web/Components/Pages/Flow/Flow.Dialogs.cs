using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
    private void OpenCancelDialog(FlowCard card, FlowMove move)
    {
        _dialogReason = "";
        _dialogError = null;
        var reasonRequired = card.Kind == FlowKind.Manufacturing;
        var showReason = card.Kind is FlowKind.Sales or FlowKind.Manufacturing;
        var prompt = reasonRequired
            ? UiText.T("Cancelling releases the remaining work. A reason is recorded in the audit trail and is required here.")
            : card.Kind == FlowKind.Sales
                ? UiText.T("Cancelling releases the remaining work. A reason is recorded in the audit trail when you give one.")
                : UiText.T("Cancelling releases the remaining quantity and closes the order.");

        _dialog = new FlowDialog(
            card,
            move,
            false,
            UiText.T("Cancel {0}?", card.Number),
            prompt,
            reasonRequired,
            showReason,
            UiText.T("Cancel document"));
    }

    private void OpenRejectDialog(FlowCard card, FlowMove move)
    {
        _dialogReason = "";
        _dialogError = null;
        _dialog = new FlowDialog(
            card,
            move,
            false,
            UiText.T("Reject {0}?", card.Number),
            UiText.T("Rejecting returns this purchase order to Draft with a reason recorded in the audit trail."),
            true,
            true,
            UiText.T("Reject order"));
    }

    private void OpenCreditDialog(FlowCard card, FlowMove move, ApiProblem problem)
    {
        _dialogReason = "";
        _dialogError = null;
        _dialog = new FlowDialog(
            card,
            move,
            true,
            UiText.T("Credit check blocked {0}", card.Number),
            UiText.T("{0} Record a credit override reason to continue; the override is audited against your account.", problem.Detail),
            true,
            true,
            UiText.T("Override and confirm"));
    }

    private void CloseDialog()
    {
        _dialog = null;
        _dialogReason = "";
        _dialogError = null;
    }

    private async Task ConfirmDialogAsync()
    {
        if (_dialog is not { } dialog)
        {
            return;
        }

        if (dialog.ReasonRequired && string.IsNullOrWhiteSpace(_dialogReason))
        {
            _dialogError = UiText.T("Enter a reason before continuing.");
            return;
        }

        var reason = _dialogReason.Trim();
        CloseDialog();
        await RunMoveAsync(dialog.Card, dialog.Move, reason.Length == 0 ? null : reason);
    }

    private async Task RunMoveAsync(FlowCard card, FlowMove move, string? reason)
    {
        _busyKey = card.Key;
        _actionProblem = null;
        _failedCard = null;

        var problem = card.Kind switch
        {
            FlowKind.Procurement => await PostProcurementMoveAsync(card, move, reason),
            FlowKind.Manufacturing => await PostProductionMoveAsync(card, move, reason),
            _ => await PostSalesMoveAsync(card, move, reason)
        };

        _busyKey = null;

        if (problem is not null)
        {
            if (move.Action == FlowAction.Confirm
                && card.Kind == FlowKind.Sales
                && string.Equals(problem.Code, "SALES_CREDIT_BLOCKED", StringComparison.Ordinal))
            {
                OpenCreditDialog(card, move, problem);
                return;
            }

            _failedCard = card;
            _actionProblem = problem;

            if (problem.Status is 409 or 412)
            {
                await LoadBoardAsync();
            }

            return;
        }

        if (move.Action == FlowAction.Cancel)
        {
            _showEnded = true;
        }

        var current = AllCards.FirstOrDefault(candidate => candidate.Kind == card.Kind && candidate.Id == card.Id);
        var placement = current is null ? UiText.T("the next stage") : Display.Label(current.Status);
        ShowToast(move.Action == FlowAction.Confirm && reason is not null
            ? UiText.T("{0} moved to {1} with a credit override reason.", card.Number, placement)
            : UiText.T("{0} moved to {1}.", card.Number, placement), current?.OpenHref);
        await CloseFlowMenusAsync();
    }

}
