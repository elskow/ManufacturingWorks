using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using ManufacturingWorks.Web;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Components.Layout;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class ItemDetail
{
    private sealed record SettingsRow(LegalEntity Entity, ItemCompanySettings? Settings);

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _problem;
    private string? _success;
    private Item? _item;
    private List<SettingsRow> _rows = [];
    private List<StockBalanceRow> _balances = [];
    private List<Warehouse> _warehouses = [];

    private sealed record StockRow(string Label, IReadOnlyList<DistributionBar.Segment> Segments)
    {
        public decimal Total => Segments.Sum(segment => segment.Count);
    }

    private IReadOnlyList<StockRow> StockByWarehouse =>
        _balances
            .GroupBy(balance => balance.WarehouseId)
            .Select(group => new StockRow(
                _warehouses.FirstOrDefault(warehouse => warehouse.Id == group.Key)?.Code ?? group.Key.ToString()[..8],
                group.GroupBy(balance => balance.StockStatus)
                    .Select(status => (Key: status.Key, Amount: status.Sum(balance => balance.Quantity.Amount)))
                    .Where(status => status.Amount != 0)
                    .OrderBy(status => status.Key, StringComparer.Ordinal)
                    .Select(status => new DistributionBar.Segment(
                        Display.Label(status.Key),
                        status.Amount,
                        StatusTone(status.Key)))
                    .ToArray()))
            .Where(row => row.Total > 0)
            .OrderByDescending(row => row.Total)
            .ToArray();

    private IReadOnlyList<string> StockStatuses =>
        _balances
            .Where(balance => balance.Quantity.Amount > 0)
            .Select(balance => balance.StockStatus)
            .Distinct()
            .OrderBy(status => status, StringComparer.Ordinal)
            .ToArray();

    private string QuantityText(decimal amount) =>
        $"{amount.ToString("#,##0.######", CultureInfo.InvariantCulture)} {_item?.BaseUom}";

    private static string StatusDetail(StockRow row) =>
        string.Join(" · ", row.Segments.Select(segment =>
            $"{segment.Label} {segment.Count.ToString("0.##", CultureInfo.InvariantCulture)}"));

    private static string StatusTone(string status) => status switch
    {
        "available" => "ok",
        "quality_hold" or "reserved" => "warn",
        "blocked" or "scrapped" => "danger",
        "in_transit" => "accent",
        _ => "muted"
    };

    [Parameter] public Guid ItemId { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadAsync();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        var item = await Api.GetAsync<ItemRead>($"items/{ItemId}");

        if (!item.Ok || item.Value is null)
        {
            _problem = item.Problem;
            return;
        }

        _item = item.Value.Item;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _problem = entities.Problem;
            return;
        }

        var rows = new List<SettingsRow>();

        foreach (var entity in entities.Value)
        {
            var read = await Api.GetAsync<ItemRead>($"items/{ItemId}?legalEntityId={entity.Id}");

            if (!read.Ok || read.Value is null)
            {
                _problem = read.Problem;
                return;
            }

            rows.Add(new SettingsRow(entity, read.Value.Settings));
        }

        _rows = rows;
        await LoadStockAsync();
    }

    private async Task LoadStockAsync()
    {
        if (!Session.HasPermission("inventory.stock.read"))
        {
            return;
        }

        var warehouses = await Api.GetAllAsync<Warehouse>("warehouses");

        if (warehouses.Ok && warehouses.Value is not null)
        {
            _warehouses = warehouses.Value;
        }

        foreach (var row in _rows.Where(row => row.Settings is not null))
        {
            var balances = await Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={row.Entity.Id}&itemId={ItemId}");

            if (balances.Ok && balances.Value is not null)
            {
                _balances.AddRange(balances.Value);
            }
        }
    }

    private async Task ReloadSettingsAsync()
    {
        _success = "Company settings saved.";
        await LoadAsync();
    }

    private async Task DeactivateAsync()
    {
        if (_item is null)
        {
            return;
        }

        _busy = true;
        _problem = null;
        _success = null;

        var result = await Api.PostAsync<Item>($"items/{_item.Id}/deactivate", ifMatch: _item.Version);

        _busy = false;

        if (!result.Ok)
        {
            _problem = result.Problem;
            return;
        }

        _success = $"Item {_item.Code} deactivated.";
        await LoadAsync();
    }
}
