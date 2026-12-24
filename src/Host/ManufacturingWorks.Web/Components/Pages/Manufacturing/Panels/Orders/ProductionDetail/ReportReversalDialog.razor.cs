using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders.ProductionDetail;

public partial class ReportReversalDialog
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter] public ProductionReport? ReversingReport { get; set; }

    [Parameter] public int ReverseRequest { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback<string> OnChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnProblem { get; set; }

    [Parameter] public EventCallback Closed { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private Guid? _reversingReportId;
    private int _reverseRequestSeen = -1;
    private string _reverseReason = "";

    protected override void OnParametersSet()
    {
        if (ReversingReport is null)
        {
            _reversingReportId = null;
            return;
        }

        if (_reversingReportId != ReversingReport.Id || ReverseRequest != _reverseRequestSeen)
        {
            _reversingReportId = ReversingReport.Id;
            _reverseRequestSeen = ReverseRequest;
            _reverseReason = "";
        }
    }

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
    }

    private async Task AbortReverseAsync()
    {
        _reverseReason = "";
        await Closed.InvokeAsync();
    }

    private async Task ReverseReportAsync()
    {
        if (ReversingReport is not { } report)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_reverseReason))
        {
            await OnProblem.InvokeAsync(Missing("reason", UiText.T("Say why the production report is being reversed.")));
            return;
        }

        await OnProblem.InvokeAsync(null);
        await SetBusyAsync(true);

        var result = await Api.PostAsync<ProductionReportReversal>(
            $"production-orders/{Order.Id}/reports/{report.Id}/reverse",
            new { reason = _reverseReason.Trim() },
            idempotencyKey: NewKey("report_reverse"),
            ifMatch: Order.Version);

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
            return;
        }

        _reverseReason = "";
        await Closed.InvokeAsync();
        await OnChanged.InvokeAsync(UiText.T("Production report {0} reversed; movement {1} posted.", report.ReportNumber ?? report.Id.ToString()[..8], result.Value.ReversalMovementReference));
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
