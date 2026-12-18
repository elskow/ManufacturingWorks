using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class PriceLists
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<LegalEntity> _entities = [];
    private List<Item> _items = [];
    private Guid? _entityId;
    private List<PriceList> _lists = [];
    private PriceList? _selectedList;
    private List<PriceListEntry> _entries = [];

    private string _newCode = "";
    private string _newName = "";

    private Guid? _entryItemId;
    private string _entryUnitPrice = "";
    private string _entryEffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _entryEffectiveTo = "";

    private bool _canManage => Session.HasPermission("masterdata.item.manage");

    private LegalEntity? SelectedEntity => _entities.FirstOrDefault(x => x.Id == _entityId);

    private IReadOnlyList<Item> SelectableItems =>
        _items
            .Where(x => x.IsActive || x.Id == _entryItemId)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            _loading = false;
            return;
        }

        await LoadAsync();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        _pageProblem = null;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value.ToList();

        if (_entityId is null)
        {
            _entityId = Scope.Resolve(_entities.Where(x => x.Status == "active").ToList());
        }

        if (_entityId is null)
        {
            return;
        }

        await LoadEntityDataAsync();
    }

    private async Task LoadEntityDataAsync()
    {
        if (_entityId is not { } entityId)
        {
            _lists = [];
            _selectedList = null;
            _entries = [];
            return;
        }

        _pageProblem = null;
        var lists = await Api.GetAllAsync<PriceList>($"price-lists?legalEntityId={entityId}");

        if (!lists.Ok || lists.Value is null)
        {
            _pageProblem = lists.Problem;
            _lists = [];
            return;
        }

        _lists = lists.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();

        if (_selectedList is { } selected)
        {
            _selectedList = _lists.FirstOrDefault(x => x.Id == selected.Id);
        }

        if (_items.Count == 0)
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (items.Ok && items.Value is not null)
            {
                _items = items.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
            }
        }
    }

    private async Task EntityChangedAsync()
    {
        _success = null;
        _actionProblem = null;
        _selectedList = null;
        _entries = [];
        Scope.Remember(_entityId);
        await LoadEntityDataAsync();
    }

    private async Task CreatePriceListAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_entityId is not { } entityId || SelectedEntity is not { } entity)
        {
            _actionProblem = FieldProblem("legalEntityId", "Choose a legal entity.");
            return;
        }

        var code = _newCode.Trim();
        var name = _newName.Trim();

        if (code.Length == 0)
        {
            _actionProblem = FieldProblem("code", "Enter a price list code.");
            return;
        }

        if (name.Length == 0)
        {
            _actionProblem = FieldProblem("name", "Enter a price list name.");
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PriceList>(
            "price-lists",
            new
            {
                legalEntityId = entityId,
                code,
                name,
                currencyCode = entity.BaseCurrency,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Price list {result.Value.Code} created in {result.Value.CurrencyCode}.";
        _newCode = "";
        _newName = "";
        await LoadEntityDataAsync();
    }

    private async Task DeactivatePriceListAsync(PriceList list)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PatchAsync<PriceList>($"price-lists/{list.Id}/deactivate", new { }, list.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Price list {result.Value.Code} deactivated.";

        if (_selectedList?.Id == list.Id)
        {
            _selectedList = result.Value;
        }

        await LoadEntityDataAsync();
    }

    private async Task SelectListAsync(PriceList list)
    {
        _actionProblem = null;
        _selectedList = list;
        _entryItemId = null;
        _entryUnitPrice = "";
        _entryEffectiveTo = "";
        await LoadEntriesAsync();
    }

    private void CloseEntries()
    {
        _selectedList = null;
        _entries = [];
        _actionProblem = null;
    }

    private async Task LoadEntriesAsync()
    {
        if (_selectedList is not { } list)
        {
            _entries = [];
            return;
        }

        _pageProblem = null;

        var entries = await Api.GetAllAsync<PriceListEntry>($"price-lists/{list.Id}/entries");

        if (!entries.Ok || entries.Value is null)
        {
            _pageProblem = entries.Problem;
            _entries = [];
            return;
        }

        _entries = entries.Value
            .OrderBy(x => ItemLabel(x.ItemId), StringComparer.Ordinal)
            .ThenByDescending(x => x.EffectiveFrom)
            .ToList();
    }

    private async Task CreateEntryAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selectedList is not { } list)
        {
            _actionProblem = FieldProblem("priceListId", "Choose a price list first.");
            return;
        }

        if (_entryItemId is not { } itemId)
        {
            _actionProblem = FieldProblem("itemId", "Choose an item.");
            return;
        }

        if (!decimal.TryParse(_entryUnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice)
            || unitPrice < 0m)
        {
            _actionProblem = FieldProblem("unitPrice", "Enter a unit price of zero or more.");
            return;
        }

        if (!DateOnly.TryParseExact(_entryEffectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            _actionProblem = FieldProblem("effectiveFrom", "Choose an effective-from date.");
            return;
        }

        DateOnly? effectiveTo = null;

        if (!string.IsNullOrWhiteSpace(_entryEffectiveTo))
        {
            if (!DateOnly.TryParseExact(_entryEffectiveTo.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
            {
                _actionProblem = FieldProblem("effectiveTo", "Choose a valid effective-to date, or leave it blank.");
                return;
            }

            effectiveTo = parsedTo;
        }

        _busy = true;

        var result = await Api.PostAsync<PriceListEntry>(
            $"price-lists/{list.Id}/entries",
            new
            {
                itemId,
                unitPrice,
                effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                effectiveTo = effectiveTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                isActive = true,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Entry created for {ItemLabel(result.Value.ItemId)} at {result.Value.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture)} {SelectedEntity?.BaseCurrency ?? ""} per {result.Value.UomCode}.";
        _entryItemId = null;
        _entryUnitPrice = "";
        _entryEffectiveTo = "";
        await LoadEntriesAsync();
    }

    private async Task DeactivateEntryAsync(PriceListEntry entry)
    {
        if (_selectedList is not { } list)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PatchAsync<PriceListEntry>(
            $"price-lists/{list.Id}/entries/{entry.Id}/deactivate",
            new { },
            entry.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Entry for {ItemLabel(result.Value.ItemId)} deactivated.";
        await LoadEntriesAsync();
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString()[..8] : $"{item.Code} · {item.Name}";
    }

    private string ItemUom(Guid itemId) =>
        _items.FirstOrDefault(x => x.Id == itemId)?.BaseUom ?? "";

    private static string StatusLabel(bool active) => active ? "Active" : "Inactive";

    private static string StatusClass(bool active) =>
        active
            ? "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-success-line bg-success-bg text-success"
            : "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-line bg-surface-2 text-muted";

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });
}
