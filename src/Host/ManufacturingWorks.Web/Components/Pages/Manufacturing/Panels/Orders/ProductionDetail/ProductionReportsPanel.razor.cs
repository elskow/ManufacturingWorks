using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders.ProductionDetail;

public partial class ProductionReportsPanel
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public bool CanOrderManage { get; set; }

    [Parameter] public bool CanConsumptionOverride { get; set; }

    [Parameter] public EventCallback<ProductionReport> OnBeginReverse { get; set; }

    [Parameter] public EventCallback<int> ReportCountChanged { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private ProductionOrder? _preparedOrder;
    private List<ProductionReport> _reports = [];
    private List<ScrapHistory> _scrapHistory = [];
    private List<ProductionReportReversal> _reversals = [];
    private List<MaterialReturn> _materialReturns = [];
    private int _reportedCount;

    protected override async Task OnParametersSetAsync()
    {
        if (ReferenceEquals(_preparedOrder, Order))
        {
            return;
        }

        _preparedOrder = Order;
        await LoadHistoryAsync();

        if (_reportedCount != _reports.Count)
        {
            _reportedCount = _reports.Count;
            await ReportCountChanged.InvokeAsync(_reports.Count);
        }
    }

    private async Task LoadHistoryAsync()
    {
        _reports = [];
        _scrapHistory = [];
        _reversals = [];
        _materialReturns = [];

        var reports = await Api.GetAsync<Page<ProductionReport>>($"production-orders/{Order.Id}/reports?limit=50");

        if (reports.Ok && reports.Value is not null)
        {
            _reports = reports.Value.Items
                .OrderByDescending(x => x.ReportedAt)
                .ThenBy(x => x.CreatedAt)
                .ToList();
        }

        var scrap = await Api.GetAsync<Page<ScrapHistory>>($"production-orders/{Order.Id}/scrap?limit=50");

        if (scrap.Ok && scrap.Value is not null)
        {
            _scrapHistory = scrap.Value.Items
                .OrderByDescending(x => x.ReportedAt)
                .ThenBy(x => x.Id)
                .ToList();
        }

        var reversals = await Api.GetAsync<Page<ProductionReportReversal>>($"production-orders/{Order.Id}/reports/reversals?limit=50");

        if (reversals.Ok && reversals.Value is not null)
        {
            _reversals = reversals.Value.Items
                .OrderByDescending(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToList();
        }

        var materialReturns = await Api.GetAsync<Page<MaterialReturn>>($"production-orders/{Order.Id}/material-returns?limit=50");

        if (materialReturns.Ok && materialReturns.Value is not null)
        {
            _materialReturns = materialReturns.Value.Items
                .OrderByDescending(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToList();
        }
    }

    private bool CanReverseReport(ProductionReport report) =>
        CanOrderManage
        && !report.Reversed
        && Order.Status != "closed"
        && (!report.Consumptions.Any(x => x.OverConsumptionQuantity.Amount > 0m) || CanConsumptionOverride);

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
