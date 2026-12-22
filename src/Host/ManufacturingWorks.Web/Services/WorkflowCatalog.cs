namespace ManufacturingWorks.Web.Services;

internal sealed record FlowColumn(
    string Key,
    string Label,
    string EmptyHint,
    string Tone,
    IReadOnlyList<string> Statuses);

internal static class WorkflowCatalog
{
    internal const string OrderToCashBoard = "order-to-cash";
    internal const string ProcureToPayBoard = "procure-to-pay";
    internal const string PlanToProduceBoard = "plan-to-produce";

    internal static readonly IReadOnlyList<string> BoardKeys =
        [OrderToCashBoard, ProcureToPayBoard, PlanToProduceBoard];

    internal static readonly FlowColumn EndedColumn =
        new("ended", "Ended", "No cancelled or rejected documents.", "ended", []);

    internal static readonly IReadOnlyList<FlowColumn> OrderToCashColumns =
    [
        new("draft", "Draft", "No orders waiting for confirmation.", "draft", ["draft"]),
        new("confirmed", "Confirmed", "No confirmed orders waiting for stock.", "open", ["confirmed"]),
        new("reserved", "Reserved", "No reserved orders waiting for delivery.", "work", ["partially_reserved", "reserved"]),
        new("delivered", "Delivered", "No delivered orders waiting for an invoice.", "done", ["partially_delivered", "delivered"]),
        new("invoiced", "Invoiced", "No invoiced or completed orders yet.", "done", ["partially_invoiced", "invoiced", "completed"])
    ];

    internal static readonly IReadOnlyList<string> SalesEndedStatuses = ["cancelled", "rejected"];

    internal static readonly IReadOnlyList<FlowColumn> ProcureToPayColumns =
    [
        new("draft", "Draft", "No purchase orders in draft.", "draft", ["draft"]),
        new("approval", "In approval", "No purchase orders waiting for approval.", "draft", ["submitted", "pending_approval"]),
        new("approved", "Approved", "No approved orders waiting for issue.", "open", ["approved"]),
        new("issued", "Issued", "No issued orders waiting for goods.", "work", ["issued"]),
        new("receiving", "Receiving", "No orders partly received.", "work", ["partially_received"]),
        new("received", "Received", "No orders fully received.", "done", ["fully_received"]),
        new("closed", "Closed", "No purchase orders closed.", "done", ["closed"])
    ];

    internal static readonly IReadOnlyList<string> ProcurementEndedStatuses = ["cancelled", "rejected"];

    internal static readonly IReadOnlyList<FlowColumn> PlanToProduceColumns =
    [
        new("planned", "Planned", "No production orders waiting for release.", "draft", ["draft", "planned"]),
        new("released", "Released", "No orders waiting to start.", "open", ["released"]),
        new("running", "In progress", "No orders currently running.", "work", ["in_progress", "on_hold"]),
        new("completed", "Completed", "No orders waiting for closing.", "done", ["completed"]),
        new("closed", "Closed", "No production orders closed.", "done", ["closed"])
    ];

    internal static readonly IReadOnlyList<string> ManufacturingEndedStatuses = ["cancelled"];

    internal static string ResolveBoard(string? board) =>
        BoardKeys.FirstOrDefault(candidate => string.Equals(candidate, board, StringComparison.OrdinalIgnoreCase))
        ?? OrderToCashBoard;

    internal static bool IsKnownBoard(string? board) =>
        board is not null && BoardKeys.Contains(board, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<FlowColumn> ColumnsFor(string board) => board switch
    {
        ProcureToPayBoard => ProcureToPayColumns,
        PlanToProduceBoard => PlanToProduceColumns,
        _ => OrderToCashColumns
    };

    internal static IReadOnlyList<string> EndedStatusesFor(string board) => board switch
    {
        ProcureToPayBoard => ProcurementEndedStatuses,
        PlanToProduceBoard => ManufacturingEndedStatuses,
        _ => SalesEndedStatuses
    };

    internal static string StageKeyFor(string board, string status) =>
        StageKeyOf(status, ColumnsFor(board), EndedStatusesFor(board));

    internal static string StageKeyOf(string status, IReadOnlyList<FlowColumn> columns, IReadOnlyList<string> endedStatuses)
    {
        if (endedStatuses.Contains(status, StringComparer.Ordinal))
        {
            return "ended";
        }

        return columns.FirstOrDefault(column => column.Statuses.Contains(status, StringComparer.Ordinal))?.Key ?? "ended";
    }

    internal static string ToneOf(string stageKey) => stageKey switch
    {
        "ended" => "ended",
        "closed" or "completed" or "invoiced" or "received" or "delivered" => "done",
        "reserved" or "issued" or "receiving" or "running" => "work",
        "confirmed" or "approved" or "released" => "open",
        _ => "draft"
    };

    internal static bool SalesCanConfirm(string status) => status == "draft";

    internal static bool SalesCanReserve(string status) =>
        status is "confirmed" or "partially_reserved" or "reserved" or "partially_delivered" or "partially_invoiced";

    internal static bool SalesCanShip(string status) =>
        status is "partially_reserved" or "reserved" or "partially_delivered" or "partially_invoiced";

    internal static bool SalesInFulfilmentPlan(string status) =>
        SalesCanConfirm(status) || SalesCanReserve(status);

    internal static bool SalesCanCancel(string status) =>
        status is "draft" or "confirmed" or "partially_reserved" or "reserved";

    internal static bool SalesConfirmedOrPartiallyReserved(string status) =>
        status is "confirmed" or "partially_reserved";

    internal static bool SalesIsReserved(string status) => status == "reserved";

    internal static bool SalesIsPartiallyDeliveredOrInvoiced(string status) =>
        status is "partially_delivered" or "partially_invoiced";

    internal static string SalesReserveTarget(string status, string stage) =>
        SalesConfirmedOrPartiallyReserved(status) ? "reserved" : stage;

    internal static bool ProcurementCanSubmit(string status) => status == "draft";

    internal static bool ProcurementInIssueStep(string status) =>
        status is "submitted" or "pending_approval" or "approved";

    internal static bool ProcurementSubmitted(string status) => status == "submitted";

    internal static bool ProcurementPendingApproval(string status) => status == "pending_approval";

    internal static bool ProcurementApproved(string status) => status == "approved";

    internal static bool ProcurementSubmittedOrPendingApproval(string status) =>
        status is "submitted" or "pending_approval";

    internal static bool ProcurementCanReceive(string status) =>
        status is "issued" or "partially_received";

    internal static bool ProcurementFullyReceived(string status) => status == "fully_received";

    internal static bool ProcurementPartiallyReceived(string status) => status == "partially_received";

    internal static bool ProcurementCanClose(string status, bool hasOutstanding) =>
        ProcurementFullyReceived(status)
        || (ProcurementPartiallyReceived(status) && !hasOutstanding);

    internal static bool ProcurementCanCancel(string status, bool canIssue) =>
        status is "draft" or "submitted" or "approved" or "issued"
        || (ProcurementPartiallyReceived(status) && canIssue);

    internal static bool ProductionCanPlan(string status) => status == "draft";

    internal static bool ProductionCanRelease(string status) =>
        status is "draft" or "planned";

    internal static bool ProductionHasReleaseStep(string status) =>
        status is "draft" or "planned" or "released";

    internal static bool ProductionIsReleased(string status) => status == "released";

    internal static bool ProductionIsInProgress(string status) => status == "in_progress";

    internal static bool ProductionCanComplete(string status) =>
        status is "in_progress" or "released";

    internal static bool ProductionIsCompleted(string status) => status == "completed";

    internal static bool ProductionIsClosed(string status) => status == "closed";

    internal static bool ProductionIsOnHold(string status) => status == "on_hold";

    internal static bool ProductionCanRunChain(string status) =>
        status is "draft" or "planned" or "released" or "in_progress";

    internal static bool ProductionCanCancel(string status) =>
        !ManufacturingEndedStatuses.Contains(status, StringComparer.Ordinal)
        && status is not ("completed" or "closed");
}
