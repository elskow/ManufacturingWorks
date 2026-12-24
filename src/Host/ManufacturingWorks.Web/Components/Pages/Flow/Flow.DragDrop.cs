using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
    private void StartDrag(FlowCard card)
    {
        if (card.Moves.Count == 0)
        {
            return;
        }

        _openMenuKey = null;
        _dragCard = card;
        _hoveredColumn = null;
    }

    private void EndDrag()
    {
        _dragCard = null;
        _hoveredColumn = null;
    }

    private void EnterColumn(FlowColumn column)
    {
        if (_dragCard is null)
        {
            return;
        }

        _hoveredColumn = column.Key;
    }

    private void LeaveColumn(FlowColumn column)
    {
        if (string.Equals(_hoveredColumn, column.Key, StringComparison.Ordinal))
        {
            _hoveredColumn = null;
        }
    }

    private FlowMove? MoveTo(FlowColumn column) =>
        _dragCard?.Moves.FirstOrDefault(move => string.Equals(move.ColumnKey, column.Key, StringComparison.Ordinal));

    private string ColumnClass(FlowColumn column)
    {
        if (_dragCard is null)
        {
            return string.Equals(column.Key, "ended", StringComparison.Ordinal)
                ? "border-dashed border-line bg-surface"
                : "border-line bg-surface-2";
        }

        if (MoveTo(column) is null)
        {
            return "border-line bg-surface-2 opacity-50";
        }

        return string.Equals(_hoveredColumn, column.Key, StringComparison.Ordinal)
            ? "is-target border-solid border-accent bg-accent-soft shadow-[0_0_0_2px_var(--color-accent)]"
            : "is-target border-dashed border-accent bg-accent-soft";
    }

    private static string DotTone(string tone) => tone switch
    {
        "open" => "bg-accent",
        "work" => "bg-warn",
        "done" => "bg-success",
        "ended" => "bg-muted",
        "danger" => "bg-danger",
        _ => "bg-line-strong"
    };

    private static string CardTone(string tone) => tone switch
    {
        "open" => "border-l-accent",
        "work" => "border-l-warn",
        "done" => "border-l-success",
        "ended" => "border-l-muted",
        "danger" => "border-l-danger",
        _ => "border-l-line-strong"
    };

    private string? DropHint(FlowColumn column) =>
        MoveTo(column) is { } move ? UiText.T("Drop to {0}", move.Label.ToLowerInvariant()) : null;

    private async Task DropOnColumnAsync(FlowColumn column)
    {
        if (_dragCard is not { } card || MoveTo(column) is not { } move)
        {
            EndDrag();
            return;
        }

        _dragCard = null;
        _hoveredColumn = null;
        await ExecuteMoveAsync(card, move);
    }

    private async Task ExecuteMoveAsync(FlowCard card, FlowMove move)
    {
        if (_busyKey is not null)
        {
            return;
        }

        _openMenuKey = null;
        await CloseFlowMenusAsync();

        if (move.Action == FlowAction.Cancel)
        {
            OpenCancelDialog(card, move);
            return;
        }

        if (move.Action == FlowAction.Reject)
        {
            OpenRejectDialog(card, move);
            return;
        }

        if (move.Action == FlowAction.Ship)
        {
            _actionProblem = null;
            _failedCard = null;
            _shipOrder = _salesOrders.FirstOrDefault(order => order.Id == card.Id);
            return;
        }

        if (move.Action == FlowAction.Receive)
        {
            _actionProblem = null;
            _failedCard = null;
            _receiveOrder = _purchaseOrders.FirstOrDefault(order => order.Id == card.Id);
            return;
        }

        if (move.Action == FlowAction.Run)
        {
            _actionProblem = null;
            _failedCard = null;
            _runOrder = _productionOrders.FirstOrDefault(order => order.Id == card.Id);
            return;
        }

        await RunMoveAsync(card, move, null);
    }

}
