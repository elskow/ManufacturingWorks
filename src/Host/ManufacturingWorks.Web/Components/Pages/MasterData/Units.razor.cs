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

public partial class Units
{
    [Parameter] public string? Section { get; set; }

    private bool IsConversions => string.Equals(Section, "conversions", StringComparison.OrdinalIgnoreCase);

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<Uom> _uoms = [];
    private List<Item> _items = [];

    private string _uomSearch = "";
    private string _uomStatusFilter = "all";

    private string _newUomCode = "";
    private string _newUomName = "";
    private string? _editingUomCode;
    private string _editUomName = "";

    private bool _canManageUoms => Session.HasPermission("masterdata.uom.manage");

    private string _selectedBaseUom = "";
    private Guid? _selectedItemId;
    private List<UomConversion> _conversions = [];
    private string _newAlternateUom = "";
    private string _newFactor = "";
    private Guid? _editingConversionId;
    private string _editConversionFactor = "";

    private bool HasUomFilters =>
        !string.IsNullOrWhiteSpace(_uomSearch) || _uomStatusFilter != "all";

    private IEnumerable<Uom> FilteredUoms =>
        _uoms
            .Where(x => string.IsNullOrWhiteSpace(_uomSearch)
                        || x.Code.Contains(_uomSearch.Trim(), StringComparison.OrdinalIgnoreCase)
                        || x.Name.Contains(_uomSearch.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(x => _uomStatusFilter switch
            {
                "active" => x.IsActive,
                "inactive" => !x.IsActive,
                _ => true,
            })
            .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<RankedBars.Item> ItemsPerBaseUnit =>
        _items
            .GroupBy(item => item.BaseUom)
            .Select(group => new RankedBars.Item(group.Key, group.Count()))
            .OrderByDescending(item => item.Value)
            .ThenBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private int ItemCountForUom(string code) =>
        _items.Count(item => string.Equals(item.BaseUom, code, StringComparison.OrdinalIgnoreCase));

    private List<Item> ItemsForBase =>
        string.IsNullOrEmpty(_selectedBaseUom)
            ? []
            : _items
                .Where(x => x.IsActive && string.Equals(x.BaseUom, _selectedBaseUom, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();

    private IEnumerable<UomConversion> FilteredConversions =>
        _selectedItemId is { } itemId
            ? _conversions.Where(x => x.ItemId == itemId)
            : _conversions;

    private void ResetUomFilters()
    {
        _uomSearch = "";
        _uomStatusFilter = "all";
    }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadAsync();

        if (IsConversions && string.IsNullOrEmpty(_selectedBaseUom) && _uoms.Any(x => x.IsActive))
        {
            await SelectDefaultBaseUomAsync();
        }

        _loading = false;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (!Session.IsAuthenticated || _loading)
        {
            return;
        }

        if (IsConversions && string.IsNullOrEmpty(_selectedBaseUom) && _uoms.Any(x => x.IsActive))
        {
            await SelectDefaultBaseUomAsync();
        }
    }

    private async Task LoadAsync()
    {
        var uoms = await Api.GetAllAsync<Uom>("uoms");

        if (!uoms.Ok || uoms.Value is null)
        {
            _pageProblem = uoms.Problem;
            return;
        }

        var items = await Api.GetAllAsync<Item>("items");

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        _uoms = uoms.Value;
        _items = items.Value;
    }

    private async Task SelectDefaultBaseUomAsync()
    {
        var preferred = _uoms.FirstOrDefault(u => u.IsActive && _items.Any(i => i.IsActive && string.Equals(i.BaseUom, u.Code, StringComparison.OrdinalIgnoreCase)))
                        ?? _uoms.FirstOrDefault(u => u.IsActive);

        if (preferred is not null)
        {
            _selectedBaseUom = preferred.Code;
            await BaseUomChangedAsync();
        }
    }

    private async Task SelectBaseUomAsync(string code)
    {
        if (string.Equals(_selectedBaseUom, code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _selectedBaseUom = code;
        await BaseUomChangedAsync();
    }

    private async Task BaseUomChangedAsync()
    {
        _selectedItemId = null;
        _newAlternateUom = "";
        _editingConversionId = null;
        _conversions = [];
        _actionProblem = null;

        if (string.IsNullOrEmpty(_selectedBaseUom))
        {
            return;
        }

        var result = await Api.GetAllAsync<UomConversion>($"uoms/{Uri.EscapeDataString(_selectedBaseUom)}/conversions");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _conversions = result.Value;
    }

    private async Task CreateUomAsync()
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.PostAsync<Uom>("uoms", new
        {
            code = _newUomCode.Trim(),
            name = _newUomName.Trim(),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Unit {0} created.", result.Value.Code);
        _newUomCode = "";
        _newUomName = "";
        await LoadAsync();
    }

    private async Task CreateConversionAsync()
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        if (_selectedItemId is not { } itemId)
        {
            _actionProblem = new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Choose an item."), 400, new Dictionary<string, string> { ["itemId"] = UiText.T("Required.") });
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<UomConversion>(
            $"uoms/{Uri.EscapeDataString(_selectedBaseUom)}/conversions",
            new
            {
                fromUom = _selectedBaseUom,
                toUom = _newAlternateUom.Trim(),
                factor = _newFactor.Trim(),
                itemId,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var createdItemId = _selectedItemId;
        _success = UiText.T("Conversion {0} → {1} created.", result.Value.FromUom, result.Value.ToUom);
        _newAlternateUom = "";
        _newFactor = "";
        await BaseUomChangedAsync();
        _selectedItemId = createdItemId;
    }

    private void StartEditConversion(UomConversion conversion)
    {
        _editingConversionId = conversion.Id;
        _editConversionFactor = conversion.Factor;
        _actionProblem = null;
        _success = null;
    }

    private void CancelEditConversion()
    {
        _editingConversionId = null;
        _editConversionFactor = "";
    }

    private async Task SaveConversionAsync(UomConversion conversion)
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.PutAsync<UomConversion>(
            $"uoms/{Uri.EscapeDataString(_selectedBaseUom)}/conversions",
            new
            {
                fromUom = conversion.FromUom,
                toUom = conversion.ToUom,
                factor = _editConversionFactor.Trim(),
                itemId = conversion.ItemId,
            },
            conversion.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _editingConversionId = null;
        _editConversionFactor = "";
        _success = UiText.T("Conversion {0} → {1} updated.", result.Value.FromUom, result.Value.ToUom);
        await ReloadConversionsAsync();
    }

    private async Task DeleteConversionAsync(UomConversion conversion)
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.DeleteAsync(
            $"uoms/{Uri.EscapeDataString(_selectedBaseUom)}/conversions?itemId={conversion.ItemId}&toUom={Uri.EscapeDataString(conversion.ToUom)}",
            conversion.Version);

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        if (_editingConversionId == conversion.Id)
        {
            _editingConversionId = null;
            _editConversionFactor = "";
        }

        _success = UiText.T("Conversion {0} → {1} removed.", conversion.FromUom, conversion.ToUom);
        await ReloadConversionsAsync();
    }

    private async Task ReloadConversionsAsync()
    {
        if (string.IsNullOrEmpty(_selectedBaseUom))
        {
            return;
        }

        var result = await Api.GetAllAsync<UomConversion>($"uoms/{Uri.EscapeDataString(_selectedBaseUom)}/conversions");

        if (result.Ok && result.Value is not null)
        {
            _conversions = result.Value;
        }
        else if (!result.Ok)
        {
            _actionProblem = result.Problem;
        }
    }

    private void StartEditUom(Uom uom)
    {
        _actionProblem = null;
        _success = null;
        _editingUomCode = uom.Code;
        _editUomName = uom.Name;
    }

    private void CancelEditUom()
    {
        _editingUomCode = null;
        _editUomName = "";
    }

    private async Task SaveUomAsync(Uom uom)
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.PatchAsync<Uom>(
            $"uoms/{Uri.EscapeDataString(uom.Code)}",
            new { name = _editUomName.Trim() },
            uom.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _editingUomCode = null;
        _editUomName = "";
        _success = UiText.T("Unit {0} updated.", result.Value.Code);
        await LoadAsync();
    }

    private async Task ToggleUomActiveAsync(Uom uom)
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var action = uom.IsActive ? "deactivate" : "reactivate";
        var result = await Api.PostAsync<Uom>(
            $"uoms/{Uri.EscapeDataString(uom.Code)}/{action}",
            ifMatch: uom.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.IsActive
            ? UiText.T("Unit {0} reactivated.", result.Value.Code)
            : UiText.T("Unit {0} deactivated.", result.Value.Code);
        await LoadAsync();
    }

    private string ItemCode(Guid id) =>
        _items.FirstOrDefault(x => x.Id == id)?.Code ?? UiText.T("None");

    private string? ItemName(Guid id) =>
        _items.FirstOrDefault(x => x.Id == id)?.Name;
}