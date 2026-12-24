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
    private List<PriceBreakDraft> _entryBreaks = [];
    private Guid? _editingEntryId;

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
            _entityId = await Scope.ResolveAsync(_entities.Where(x => x.Status == "active").ToList());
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
            _actionProblem = FieldProblem("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        var code = _newCode.Trim();
        var name = _newName.Trim();

        if (code.Length == 0)
        {
            _actionProblem = FieldProblem("code", UiText.T("Enter a price list code."));
            return;
        }

        if (name.Length == 0)
        {
            _actionProblem = FieldProblem("name", UiText.T("Enter a price list name."));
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

        _success = UiText.T("Price list {0} created in {1}.", result.Value.Code, result.Value.CurrencyCode);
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

        _success = UiText.T("Price list {0} deactivated.", result.Value.Code);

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
        _editingEntryId = null;
        _entryItemId = null;
        _entryUnitPrice = "";
        _entryEffectiveTo = "";
        _entryBreaks = [];
        await LoadEntriesAsync();
    }

    private void StartEditEntry(PriceListEntry entry)
    {
        _actionProblem = null;
        _success = null;
        _editingEntryId = entry.Id;
        _entryItemId = entry.ItemId;
        _entryUnitPrice = entry.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture);
        _entryEffectiveFrom = entry.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _entryEffectiveTo = entry.EffectiveTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        _entryBreaks = entry.Breaks
            .OrderBy(x => x.MinimumQuantity)
            .Select(x => new PriceBreakDraft
            {
                MinimumQuantity = x.MinimumQuantity.ToString("0.######", CultureInfo.InvariantCulture),
                UnitPrice = x.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture),
            })
            .ToList();
    }

    private void CancelEditEntry()
    {
        _editingEntryId = null;
        _entryItemId = null;
        _entryUnitPrice = "";
        _entryEffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _entryEffectiveTo = "";
        _entryBreaks = [];
        _actionProblem = null;
    }

    private void AddBreakDraft()
    {
        _actionProblem = null;
        _entryBreaks.Add(new PriceBreakDraft());
    }

    private void RemoveBreakDraft(PriceBreakDraft draft) => _entryBreaks.Remove(draft);

    private void CloseEntries()
    {
        _selectedList = null;
        _entries = [];
        _entryBreaks = [];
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
            _actionProblem = FieldProblem("priceListId", UiText.T("Choose a price list first."));
            return;
        }

        if (_entryItemId is not { } itemId)
        {
            _actionProblem = FieldProblem("itemId", UiText.T("Choose an item."));
            return;
        }

        if (!decimal.TryParse(_entryUnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice)
            || unitPrice <= 0m)
        {
            _actionProblem = FieldProblem("unitPrice", UiText.T("Enter a unit price greater than zero."));
            return;
        }

        if (!DateOnly.TryParseExact(_entryEffectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            _actionProblem = FieldProblem("effectiveFrom", UiText.T("Choose an effective-from date."));
            return;
        }

        DateOnly? effectiveTo = null;

        if (!string.IsNullOrWhiteSpace(_entryEffectiveTo))
        {
            if (!DateOnly.TryParseExact(_entryEffectiveTo.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
            {
                _actionProblem = FieldProblem("effectiveTo", UiText.T("Choose a valid effective-to date, or leave it blank."));
                return;
            }

            effectiveTo = parsedTo;
        }

        var breaks = new List<object>();
        var previousMinimum = 0m;

        if (_entryBreaks.Count > 100)
        {
            _actionProblem = BreakProblem("breaks", UiText.T("At most 100 price breaks are allowed."));
            return;
        }

        for (var index = 0; index < _entryBreaks.Count; index++)
        {
            var draft = _entryBreaks[index];

            if (!TryBreakQuantity(draft.MinimumQuantity, out var minimumQuantity)
                || minimumQuantity <= previousMinimum)
            {
                _actionProblem = BreakProblem(
                    $"breaks[{index}].minimumQuantity",
                    index == 0
                        ? UiText.T("Enter a minimum quantity greater than zero.")
                        : UiText.T("Each break minimum quantity must be greater than the previous break."));
                return;
            }

            if (!TryBreakPrice(draft.UnitPrice, out var breakPrice))
            {
                _actionProblem = BreakProblem(
                    $"breaks[{index}].unitPrice",
                    UiText.T("Enter a price zero or greater."));
                return;
            }

            previousMinimum = minimumQuantity;
            breaks.Add(new { minimumQuantity, unitPrice = breakPrice });
        }

        _busy = true;
        object effectiveToValue = effectiveTo is { } endTo
            ? endTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : ApiNull.Value;
        ApiResponse<PriceListEntry> result;

        if (_editingEntryId is { } editingId)
        {
            var existing = _entries.FirstOrDefault(x => x.Id == editingId);

            if (existing is null)
            {
                _busy = false;
                _actionProblem = FieldProblem("entryId", UiText.T("The price-list entry no longer exists."));
                return;
            }

            result = await Api.PatchAsync<PriceListEntry>(
                $"price-lists/{list.Id}/entries/{editingId}",
                new
                {
                    itemId,
                    unitPrice,
                    effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    effectiveTo = effectiveToValue,
                    isActive = existing.IsActive,
                    breaks,
                },
                existing.Version);
        }
        else
        {
            result = await Api.PostAsync<PriceListEntry>(
                $"price-lists/{list.Id}/entries",
                new
                {
                    itemId,
                    unitPrice,
                    effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    effectiveTo = effectiveToValue,
                    isActive = true,
                    breaks,
                });
        }

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = _editingEntryId is null
            ? UiText.T("Entry created for {0} at {1} {2} per {3}.", ItemLabel(result.Value.ItemId), result.Value.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture), SelectedEntity?.BaseCurrency ?? "", result.Value.UomCode)
            : UiText.T("Entry updated for {0} at {1} {2} per {3}.", ItemLabel(result.Value.ItemId), result.Value.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture), SelectedEntity?.BaseCurrency ?? "", result.Value.UomCode);
        _editingEntryId = null;
        _entryItemId = null;
        _entryUnitPrice = "";
        _entryEffectiveTo = "";
        _entryBreaks = [];
        await LoadEntriesAsync();
    }

    private async Task ReactivateEntryAsync(PriceListEntry entry)
    {
        if (_selectedList is not { } list)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PatchAsync<PriceListEntry>(
            $"price-lists/{list.Id}/entries/{entry.Id}",
            new { isActive = true },
            entry.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Entry for {0} reactivated.", ItemLabel(result.Value.ItemId));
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

        _success = UiText.T("Entry for {0} deactivated.", ItemLabel(result.Value.ItemId));
        await LoadEntriesAsync();
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString()[..8] : $"{item.Code} · {item.Name}";
    }

    private string ItemUom(Guid itemId) =>
        _items.FirstOrDefault(x => x.Id == itemId)?.BaseUom ?? "";

    private static bool TryBreakQuantity(string raw, out decimal value) =>
        decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value > 0m;

    private static bool TryBreakPrice(string raw, out decimal value) =>
        decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value >= 0m;

    private static string BreaksLabel(IReadOnlyList<PriceBreak> breaks) =>
        breaks.Count == 0
            ? "—"
            : string.Join(", ", breaks
                .OrderBy(x => x.MinimumQuantity)
                .Select(x => $"{x.MinimumQuantity.ToString("0.######", CultureInfo.InvariantCulture)}+: {x.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture)}"));

    private static ApiProblem BreakProblem(string field, string detail) =>
        new("MASTERDATA_PRICE_BREAK_INVALID", detail, 422, new Dictionary<string, string> { [field] = detail });

    private static string StatusLabel(bool active) => active ? UiText.T("Active") : UiText.T("Inactive");

    private static string StatusClass(bool active) =>
        active
            ? "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-success-line bg-success-bg text-success"
            : "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-line bg-surface-2 text-muted";

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private sealed class PriceBreakDraft
    {
        public string MinimumQuantity { get; set; } = "";
        public string UnitPrice { get; set; } = "";
    }
}
