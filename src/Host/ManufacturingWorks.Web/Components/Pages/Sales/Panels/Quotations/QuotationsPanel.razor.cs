using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Quotations;

public partial class QuotationsPanel
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "USD";

    [Parameter] public int RefreshVersion { get; set; }

    [Parameter] public Guid? PreselectQuotationId { get; set; }

    private List<Quotation> _quotations = [];
    private List<SalesOrder> _orders = [];
    private List<DeliveryRequest> _deliveries = [];
    private List<CustomerInvoiceRequest> _invoiceRequests = [];
    private List<Item> _items = [];
    private List<BusinessPartner> _partners = [];

    private string _quotationFilter = "";
    private string? _quotationStatusFilter;
    private string _quotationSort = "date";
    private bool _quotationSortDescending = true;
    private Quotation? _selectedQuotation;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadedRefreshVersion;
    private Guid? _appliedQuotationPreselect;
    private bool _loaded;

    private bool _canOrderManage => Session.HasPermission("sales.order.manage");

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(_partners, customerId);

    private void HandleRowKeyDown(KeyboardEventArgs e, Action select) => SalesPanelHelpers.HandleRowKeyDown(e, select);

    private List<(string Status, int Count)> QuotationStatusGroups =>
        _quotations.GroupBy(q => q.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<Quotation> FilteredQuotations
    {
        get
        {
            var scoped = _quotationStatusFilter is { } status
                ? _quotations.Where(q => q.Status == status)
                : _quotations;
            var query = _quotationFilter.Trim();
            var quotations = query.Length == 0
                ? scoped
                : scoped.Where(q =>
                    q.QuotationNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || CustomerLabel(q.CustomerId).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || Display.Label(q.Status).Contains(query, StringComparison.OrdinalIgnoreCase));
            return SortQuotations(quotations);
        }
    }

    private void SortQuotationsBy(string field)
    {
        if (_quotationSort == field)
        {
            _quotationSortDescending = !_quotationSortDescending;
        }
        else
        {
            _quotationSort = field;
            _quotationSortDescending = field is "date" or "valid" or "total";
        }
    }

    private List<Quotation> SortQuotations(IEnumerable<Quotation> quotations)
    {
        Func<Quotation, IComparable> key = _quotationSort switch
        {
            "number" => quotation => quotation.QuotationNumber,
            "customer" => quotation => CustomerLabel(quotation.CustomerId),
            "status" => quotation => quotation.Status,
            "valid" => quotation => quotation.ValidityEndDate,
            "total" => quotation => quotation.TotalAmount.AmountValue,
            _ => quotation => quotation.QuotationDate,
        };

        return _quotationSortDescending
            ? quotations.OrderByDescending(key).ToList()
            : quotations.OrderBy(key).ToList();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        if (!_loaded || entityId != _loadedEntityId)
        {
            ResetState();
            _loaded = true;
            _loadedEntityId = entityId;
            _loadedRefreshVersion = RefreshVersion;
            await LoadAsync();

            if (EntityId != entityId)
            {
                return;
            }

            ApplyPreselect();
            return;
        }

        if (RefreshVersion != _loadedRefreshVersion)
        {
            _loadedRefreshVersion = RefreshVersion;
            _pageProblem = null;
            _actionProblem = null;
            _success = null;
            await LoadAsync();

            if (EntityId != entityId)
            {
                return;
            }

            ApplyPreselect();
            return;
        }

        ApplyPreselect();
    }

    private void ResetState()
    {
        _quotations = [];
        _orders = [];
        _deliveries = [];
        _invoiceRequests = [];
        _items = [];
        _partners = [];
        _quotationStatusFilter = null;
        _selectedQuotation = null;
        _busy = false;
        _pageProblem = null;
        _actionProblem = null;
        _success = null;
        _appliedQuotationPreselect = null;
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var quotations = await Api.GetAllAsync<Quotation>($"quotations?legalEntityId={entityId}");
        var orders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");
        var deliveries = await Api.GetAllAsync<DeliveryRequest>($"delivery-requests?legalEntityId={entityId}");
        var invoiceRequests = await Api.GetAllAsync<CustomerInvoiceRequest>($"customer-invoice-requests?legalEntityId={entityId}");
        var items = await Api.GetAllAsync<Item>($"items?legalEntityId={entityId}&sellable=true");
        var partners = await Api.GetAllAsync<BusinessPartner>($"business-partners?legalEntityId={entityId}&customer=true");

        if (EntityId != entityId)
        {
            return;
        }

        if (!quotations.Ok || quotations.Value is null)
        {
            _pageProblem = quotations.Problem;
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!deliveries.Ok || deliveries.Value is null)
        {
            _pageProblem = deliveries.Problem;
            return;
        }

        if (!invoiceRequests.Ok || invoiceRequests.Value is null)
        {
            _pageProblem = invoiceRequests.Problem;
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!partners.Ok || partners.Value is null)
        {
            _pageProblem = partners.Problem;
            return;
        }

        _quotations = quotations.Value.OrderByDescending(x => x.QuotationDate).ToList();
        _orders = orders.Value.OrderByDescending(x => x.OrderDate).ToList();
        _deliveries = deliveries.Value.Where(x => x.LegalEntityId == entityId).OrderByDescending(x => x.ShipDate).ToList();
        _invoiceRequests = invoiceRequests.Value.OrderByDescending(x => x.RequestedAt).ToList();
        _items = items.Value;
        _partners = partners.Value;
    }

    private void ApplyPreselect()
    {
        if (PreselectQuotationId is not { } quotationId
            || _appliedQuotationPreselect == quotationId
            || _quotations.Count == 0)
        {
            return;
        }

        var quotation = _quotations.FirstOrDefault(x => x.Id == quotationId);

        if (quotation is null)
        {
            return;
        }

        _appliedQuotationPreselect = quotationId;
        _selectedQuotation = quotation;
    }

    private void SelectQuotation(Quotation quotation) =>
        _selectedQuotation = _selectedQuotation?.Id == quotation.Id ? null : quotation;

    private async Task IssueQuotationAsync(Quotation quotation)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Quotation>($"quotations/{quotation.Id}/issue", null, ifMatch: quotation.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Quotation {0} issued and confirmed.", result.Value.QuotationNumber);
        await LoadAsync();
        _selectedQuotation = _quotations.FirstOrDefault(x => x.Id == quotation.Id);
    }

    private async Task RejectQuotationAsync(Quotation quotation)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Quotation>(
            $"quotations/{quotation.Id}/reject",
            new { reason = "Rejected from the web console." },
            ifMatch: quotation.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Quotation {0} rejected.", result.Value.QuotationNumber);
        await LoadAsync();
        _selectedQuotation = _quotations.FirstOrDefault(x => x.Id == quotation.Id);
    }

    private async Task AcceptQuotationAsync(Quotation quotation)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Quotation>($"quotations/{quotation.Id}/accept", null, ifMatch: quotation.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Quotation {0} accepted.", result.Value.QuotationNumber);
        await LoadAsync();
        _selectedQuotation = _quotations.FirstOrDefault(x => x.Id == quotation.Id);
    }

    private async Task OnQuotationCreatedAsync(Quotation quotation)
    {
        _actionProblem = null;
        _success = UiText.T("Quotation {0} created.", quotation.QuotationNumber);
        await LoadAsync();
        _selectedQuotation = _quotations.FirstOrDefault(x => x.Id == quotation.Id);
    }

    private async Task CreateRevisionAsync(Quotation quotation)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<QuotationRevision>(
            $"quotations/{quotation.Id}/revisions",
            null,
            ifMatch: quotation.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Revision {0} of quotation {1} created as draft.", result.Value.RevisionNumber, quotation.QuotationNumber);
        await LoadAsync();
        _selectedQuotation = _quotations.FirstOrDefault(x => x.Id == quotation.Id);
    }

    private static (decimal Total, string Currency) QuotationTotals(IReadOnlyList<Quotation> quotations) =>
        (
            quotations.Sum(quotation => quotation.TotalAmount.AmountValue),
            quotations.FirstOrDefault()?.TotalAmount.Currency ?? ""
        );
}
