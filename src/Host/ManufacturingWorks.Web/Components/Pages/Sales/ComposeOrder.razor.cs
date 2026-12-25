using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Sales;

public partial class ComposeOrder
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private WorkspaceScope Scope { get; set; } = null!;

    private bool _loading = true;
    private bool _busy;
    private bool _accessDenied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;

    private IReadOnlyList<LegalEntity> _entities = [];
    private IReadOnlyList<BusinessPartner> _customers = [];
    private IReadOnlyList<Item> _items = [];
    private IReadOnlyList<Warehouse> _warehouses = [];
    private readonly Dictionary<Guid, IReadOnlyList<StorageLocation>> _locations = [];

    private Guid? _entityId;
    private Guid? _customerId;
    private Guid? _warehouseId;
    private string _search = "";
    private string _orderDate = "";
    private string _deliveryDate = "";
    private List<ComposeLine> _lines = [];
    private SalesOrder? _created;
    private string _trayAnnouncement = "";

    private Item? _dragItem;
    private BusinessPartner? _dragCustomer;

    private bool CanCompose => Session.HasPermission("sales.order.manage");

    private string Currency => _entities.FirstOrDefault(entity => entity.Id == _entityId)?.BaseCurrency ?? "USD";

    private string TodayText
    {
        get
        {
            var zone = _entities.FirstOrDefault(entity => entity.Id == _entityId)?.TimeZone;

            if (string.IsNullOrWhiteSpace(zone))
            {
                return DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            try
            {
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(zone));
                return DateOnly.FromDateTime(local.DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            catch (TimeZoneNotFoundException)
            {
                return DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            catch (InvalidTimeZoneException)
            {
                return DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }
    }

    private IReadOnlyList<Item> FilteredItems
    {
        get
        {
            var query = _search.Trim();

            return _items
                .Where(item => item.IsActive)
                .Where(item => query.Length == 0
                    || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || item.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.Code, StringComparer.Ordinal)
                .Take(80)
                .ToArray();
        }
    }

    private IReadOnlyList<BusinessPartner> FilteredCustomers
    {
        get
        {
            var query = _search.Trim();

            return _customers
                .Where(customer => customer.IsActive && customer.IsCustomer)
                .Where(customer => query.Length == 0
                    || customer.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || customer.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(customer => customer.Code, StringComparer.Ordinal)
                .Take(24)
                .ToArray();
        }
    }

    private BusinessPartner? Customer => _customers.FirstOrDefault(customer => customer.Id == _customerId);

    private decimal Total
    {
        get
        {
            var total = 0m;

            foreach (var line in _lines)
            {
                if (TryDecimal(line.Quantity, out var quantity) && TryDecimal(line.UnitPrice, out var price))
                {
                    total += quantity * price;
                }
            }

            return total;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        if (!CanCompose)
        {
            _accessDenied = true;
            _loading = false;
            return;
        }

        await LoadReferenceAsync();

        _entityId = await Scope.ResolveAsync(_entities);
        Scope.Remember(_entityId);
        await LoadEntityAsync();

        _orderDate = TodayText;
        _deliveryDate = NextWeek();
        _loading = false;
    }

    private async Task LoadReferenceAsync()
    {
        _pageProblem = null;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value
            .Where(entity => entity.Status == "active")
            .OrderBy(entity => entity.Code, StringComparer.Ordinal)
            .ToArray();

    }

    private async Task LoadEntityAsync()
    {
        _warehouses = [];
        _locations.Clear();

        if (_entityId is not { } entityId)
        {
            return;
        }

        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={entityId}");

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = warehouses.Problem;
            return;
        }

        _warehouses = warehouses.Value
            .Where(warehouse => warehouse.Status == "active")
            .OrderBy(warehouse => warehouse.Code, StringComparer.Ordinal)
            .ToArray();
        _warehouseId = _warehouses.FirstOrDefault()?.Id;

        var customers = await Api.GetAllAsync<BusinessPartner>($"business-partners?legalEntityId={entityId}&customer=true");

        if (!customers.Ok || customers.Value is null)
        {
            _pageProblem = customers.Problem;
            return;
        }

        _customers = customers.Value;

        var items = await Api.GetAllAsync<Item>($"items?legalEntityId={entityId}&sellable=true");

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        _items = items.Value;
    }

    private void StartItemDrag(Item item)
    {
        _dragItem = item;
        _dragCustomer = null;
    }

    private void StartCustomerDrag(BusinessPartner customer)
    {
        _dragCustomer = customer;
        _dragItem = null;
    }

    private void EndDrag()
    {
        _dragItem = null;
        _dragCustomer = null;
    }

    private void DropItem()
    {
        if (_dragItem is { } item)
        {
            AddItem(item);
        }

        EndDrag();
    }

    private void DropCustomer()
    {
        if (_dragCustomer is { } customer)
        {
            _customerId = customer.Id;
        }

        EndDrag();
    }

    private void SelectCustomer(BusinessPartner customer) => _customerId = customer.Id;

    private void AddItem(Item item)
    {
        if (_created is not null)
        {
            return;
        }

        var existing = _lines.FirstOrDefault(line => line.ItemId == item.Id);

        if (existing is not null)
        {
            if (TryDecimal(existing.Quantity, out var quantity))
            {
                existing.Quantity = Amount(quantity + 1);
                _trayAnnouncement = UiText.T("{0} quantity raised to {1}.", item.Name, existing.Quantity);
            }

            return;
        }

        _lines.Add(new ComposeLine
        {
            ItemId = item.Id,
            ItemCode = item.Code,
            ItemName = item.Name,
            Uom = item.BaseUom,
            Quantity = "1",
            UnitPrice = ""
        });

        _trayAnnouncement = _lines.Count == 1
            ? UiText.T("{0} added. {1} line in the order tray.", item.Name, _lines.Count)
            : UiText.T("{0} added. {1} lines in the order tray.", item.Name, _lines.Count);
    }

    private void RemoveLine(ComposeLine line)
    {
        _lines.Remove(line);
        _trayAnnouncement = _lines.Count == 1
            ? UiText.T("{0} removed. {1} line in the order tray.", line.ItemName, _lines.Count)
            : UiText.T("{0} removed. {1} lines in the order tray.", line.ItemName, _lines.Count);
    }

    private async Task EntityChangedAsync()
    {
        Scope.Remember(_entityId);
        _actionProblem = null;
        _created = null;
        _lines.Clear();
        _customerId = null;
        await LoadEntityAsync();
    }

    private async Task CreateOrderAsync()
    {
        if (_busy || _created is not null)
        {
            return;
        }

        _actionProblem = null;

        if (_entityId is not { } entityId)
        {
            _actionProblem = Problem("sales.legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        if (_customerId is not { } customerId)
        {
            _actionProblem = Problem("sales.customerId", UiText.T("Choose a customer before creating the order."));
            return;
        }

        if (_warehouseId is not { } warehouseId)
        {
            _actionProblem = Problem("sales.warehouseId", UiText.T("This legal entity has no active warehouse."));
            return;
        }

        if (_lines.Count == 0)
        {
            _actionProblem = Problem("sales.lines", UiText.T("Drag at least one item into the order tray."));
            return;
        }

        if (!SheetInputs.TryDate(_orderDate, out var orderDate) || !SheetInputs.TryDate(_deliveryDate, out var deliveryDate))
        {
            _actionProblem = Problem("sales.orderDate", UiText.T("Enter both dates as yyyy-MM-dd."));
            return;
        }

        var locationId = await DefaultLocationAsync(warehouseId);
        var lines = new List<object>();

        foreach (var line in _lines)
        {
            if (!TryDecimal(line.Quantity, out var quantity) || quantity <= 0)
            {
                _actionProblem = Problem("sales.lines.quantity", UiText.T("{0}: enter a quantity greater than zero.", line.ItemName));
                return;
            }

            if (!TryDecimal(line.UnitPrice, out var price) || price < 0)
            {
                _actionProblem = Problem("sales.lines.unitPrice", UiText.T("{0}: enter an explicit unit price.", line.ItemName));
                return;
            }

            lines.Add(new
            {
                itemId = line.ItemId,
                quantity = new { value = Amount(quantity), uom = line.Uom },
                warehouseId,
                storageLocationId = locationId,
                unitPrice = new { amount = Amount(price), currency = Currency }
            });
        }

        _busy = true;
        var result = await Api.PostAsync<SalesOrder>("sales-orders", new
        {
            legalEntityId = entityId,
            customerId,
            sourceQuotationId = (Guid?)null,
            orderDate = orderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            requestedDeliveryDate = deliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            lines
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _created = result.Value;
        _lines = [];
    }

    private async Task<Guid?> DefaultLocationAsync(Guid warehouseId)
    {
        if (!_locations.TryGetValue(warehouseId, out var locations))
        {
            var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

            if (!result.Ok || result.Value is null)
            {
                return null;
            }

            locations = result.Value;
            _locations[warehouseId] = locations;
        }

        return locations.FirstOrDefault(location => location.IsDefault)?.Id
            ?? locations.FirstOrDefault(location => location.Status == "active")?.Id;
    }

    private string LineTotal(ComposeLine line) =>
        TryDecimal(line.Quantity, out var quantity) && TryDecimal(line.UnitPrice, out var price)
            ? Display.Money(quantity * price, Currency)
            : "—";

    private void ComposeAnother()
    {
        _created = null;
        _actionProblem = null;
        _search = "";
    }

    private string NextWeek()
    {
        if (!SheetInputs.TryDate(TodayText, out var today))
        {
            return TodayText;
        }

        return today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static ApiProblem Problem(string code, string detail) =>
        new(code, detail, 422, new Dictionary<string, string>());

    private static string Amount(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static bool TryDecimal(string? raw, out decimal value) =>
        decimal.TryParse(raw?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    private sealed class ComposeLine
    {
        public Guid ItemId { get; init; }

        public string ItemCode { get; init; } = "";

        public string ItemName { get; init; } = "";

        public string Uom { get; init; } = "";

        public string Quantity { get; set; } = "";

        public string UnitPrice { get; set; } = "";
    }
}
