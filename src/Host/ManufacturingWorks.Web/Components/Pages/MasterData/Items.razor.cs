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

public partial class Items
{
    private static readonly string[] ItemTypes =
    [
        "raw_material", "packaging", "component", "semi_finished",
        "finished_good", "consumable", "service", "non_stock",
    ];

    private bool _canManage => Session.HasPermission("masterdata.item.manage");

    private bool _createMode;
    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<Item> _items = [];

    private IReadOnlyList<(string Type, string Label, int Count)> ItemTypeCounts =>
        _items
            .GroupBy(item => item.ItemType)
            .OrderByDescending(group => group.Count())
            .Select(group => (group.Key, Display.Label(group.Key), group.Count()))
            .ToArray();

    private IReadOnlyList<DistributionBar.Segment> ItemsByType =>
        ItemTypeCounts
            .Select(entry => new DistributionBar.Segment(entry.Label, entry.Count, ToneForItemType(entry.Type)))
            .ToArray();

    private static string ToneForItemType(string itemType) => itemType switch
    {
        "raw_material" => "accent",
        "finished_good" => "ok",
        "consumable" => "warn",
        _ => "muted"
    };

    private List<Uom> _uoms = [];
    private List<ItemCategory> _categories = [];

    private string _codeFilter = "";
    private string _activeFilter = "all";
    private string _typeFilter = "all";

    private string _newCode = "";
    private string _newName = "";
    private string _newDescription = "";
    private string _newItemType = "raw_material";
    private string _newBaseUom = "";
    private Guid? _newCategoryId;
    private string _newTracking = "none";
    private bool _newExpiryRequired;
    private int? _newShelfLifeDays;

    private bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(_codeFilter)
        || _activeFilter != "all"
        || _typeFilter != "all";

    private IEnumerable<Item> FilteredItems =>
        _items
            .Where(x => string.IsNullOrWhiteSpace(_codeFilter)
                        || x.Code.Contains(_codeFilter.Trim(), StringComparison.OrdinalIgnoreCase)
                        || x.Name.Contains(_codeFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(x => _typeFilter == "all" || string.Equals(x.ItemType, _typeFilter, StringComparison.Ordinal))
            .Where(x => _activeFilter switch
            {
                "active" => x.IsActive,
                "inactive" => !x.IsActive,
                _ => true,
            })
            .OrderBy(x => x.Code);

    private void ToggleTypeFilter(string itemType)
    {
        _typeFilter = string.Equals(_typeFilter, itemType, StringComparison.Ordinal) ? "all" : itemType;
    }

    private void CategoryChanged()
    {
        if (_newCategoryId is { } categoryId && _categories.FirstOrDefault(x => x.Id == categoryId) is { } category)
        {
            _newTracking = category.DefaultTrackingPolicy;
            _newExpiryRequired = false;
        }
    }

    private void ResetFilters()
    {
        _codeFilter = "";
        _activeFilter = "all";
        _typeFilter = "all";
    }

    private void OpenItem(Guid id)
    {
        Nav.NavigateTo($"/items/{id}");
    }

    protected override void OnInitialized()
    {
        Nav.LocationChanged += HandleLocationChanged;
        _createMode = IsCreatePath();
    }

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
        var items = await Api.GetAllAsync<Item>("items");

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        var uoms = await Api.GetAllAsync<Uom>("uoms");

        if (!uoms.Ok || uoms.Value is null)
        {
            _pageProblem = uoms.Problem;
            return;
        }

        var categories = await Api.GetAllAsync<ItemCategory>("item-categories");

        if (!categories.Ok || categories.Value is null)
        {
            _pageProblem = categories.Problem;
            return;
        }

        _items = items.Value;
        _uoms = uoms.Value;

        if (_newBaseUom.Length == 0)
        {
            _newBaseUom = _uoms.FirstOrDefault(x => x.IsActive)?.Code ?? "";
        }

        _categories = categories.Value;
    }

    private async Task CreateAsync()
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.PostAsync<Item>("items", new
        {
            code = _newCode.Trim(),
            name = _newName.Trim(),
            description = NullIfEmpty(_newDescription),
            itemType = _newItemType,
            baseUom = _newBaseUom,
            categoryId = _newCategoryId,
            trackingPolicy = _newTracking,
            expiryRequired = _newTracking == "lot" && _newExpiryRequired,
            shelfLifeDays = _newShelfLifeDays,
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        Nav.NavigateTo($"/items/{result.Value.Id}");
    }

    private void HandleLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        _createMode = IsCreatePath();
        _ = InvokeAsync(StateHasChanged);
    }

    private bool IsCreatePath() =>
        Nav.Uri.Split('?')[0].TrimEnd('/').EndsWith("/items/new", StringComparison.OrdinalIgnoreCase);

    private async Task DeactivateAsync(Item item)
    {
        _actionProblem = null;
        _success = null;
        var result = await Api.PostAsync<Item>($"items/{item.Id}/deactivate", ifMatch: item.Version);

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Item {0} deactivated.", item.Code);
        await LoadAsync();
    }

    public void Dispose()
    {
        Nav.LocationChanged -= HandleLocationChanged;
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}