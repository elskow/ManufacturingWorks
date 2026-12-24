using Blazicons;
using System.Globalization;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Quotations;

public partial class QuotationDetail
{
    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public Quotation Quotation { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<CustomerInvoiceRequest> InvoiceRequests { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<Quotation> OnIssue { get; set; }

    [Parameter] public EventCallback<Quotation> OnAccept { get; set; }

    [Parameter] public EventCallback<Quotation> OnReject { get; set; }

    [Parameter] public EventCallback<Quotation> OnCreateRevision { get; set; }

    private static readonly string[] QuotationProgressSteps = ["Draft", "Confirmed", "Accepted"];

    private List<QuotationRevision> _revisions = [];
    private Guid? _selectedRevisionId;
    private ApiProblem? _revisionsProblem;
    private Guid? _loadedRevisionQuotationId;
    private Guid _loadedRevisionCurrentId;
    private int _loadedRevisionVersion;
    private bool _printBusy;
    private ApiProblem? _printProblem;

    private bool _canOrderManage => Session.HasPermission("sales.order.manage");

    private QuotationRevision? SelectedRevision =>
        _revisions.FirstOrDefault(x => x.Id == _selectedRevisionId);

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedRevisionQuotationId == Quotation.Id
            && _loadedRevisionCurrentId == Quotation.CurrentRevisionId
            && _loadedRevisionVersion == Quotation.Version)
        {
            return;
        }

        var currentChanged = _loadedRevisionQuotationId != Quotation.Id
            || _loadedRevisionCurrentId != Quotation.CurrentRevisionId;
        _loadedRevisionQuotationId = Quotation.Id;
        _loadedRevisionCurrentId = Quotation.CurrentRevisionId;
        _loadedRevisionVersion = Quotation.Version;
        await LoadRevisionsAsync(currentChanged);
    }

    private async Task LoadRevisionsAsync(bool selectCurrent)
    {
        var quotationId = Quotation.Id;
        _revisionsProblem = null;
        var result = await Api.GetAllAsync<QuotationRevision>($"quotations/{quotationId}/revisions");

        if (quotationId != Quotation.Id || _loadedRevisionCurrentId != Quotation.CurrentRevisionId)
        {
            return;
        }

        if (!result.Ok || result.Value is null)
        {
            _revisionsProblem = result.Problem;
            _revisions = [];
            _selectedRevisionId = null;
            return;
        }

        _revisions = result.Value.OrderByDescending(x => x.RevisionNumber).ToList();

        if (selectCurrent
            || _selectedRevisionId is null
            || _revisions.All(x => x.Id != _selectedRevisionId))
        {
            _selectedRevisionId = _revisions.FirstOrDefault(x => x.IsCurrent)?.Id ?? _revisions.FirstOrDefault()?.Id;
        }
    }

    private string RevisionLabel(QuotationRevision revision) =>
        revision.IsCurrent
            ? UiText.T("Revision {0} · {1} · current", revision.RevisionNumber, Display.Label(revision.Status))
            : UiText.T("Revision {0} · {1}", revision.RevisionNumber, Display.Label(revision.Status));

    private void SelectRevision(ChangeEventArgs args) =>
        _selectedRevisionId = Guid.TryParse(args.Value?.ToString(), out var revisionId) ? revisionId : null;

    private async Task PrintAsync()
    {
        if (_printBusy)
        {
            return;
        }

        _printBusy = true;
        _printProblem = null;

        try
        {
            _printProblem = await DocumentPrinter.PrintAsync(Api, JS, $"quotations/{Quotation.Id}/document");
        }
        finally
        {
            _printBusy = false;
        }
    }

    private BusinessPartner? CustomerPartner =>
        Partners.FirstOrDefault(x => x.Id == Quotation.CustomerId);

    private Item? FindItem(Guid itemId) =>
        Items.FirstOrDefault(x => x.Id == itemId);

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private void PrepareOrderFromQuotation() =>
        Nav.NavigateTo($"/sales/orders?entity={Quotation.LegalEntityId}&source={Quotation.Id}#create-sales-order");

    private SalesOrder? LinkedOrderFor(Quotation quotation) =>
        Orders.FirstOrDefault(x => x.SourceQuotationId == quotation.Id);

    private SalesOrder? ActiveLinkedOrderFor(Quotation quotation) =>
        Orders.FirstOrDefault(x => x.SourceQuotationId == quotation.Id && x.Status != "cancelled");

    private static string DiscountLabel(string value) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? $"{parsed:0.##}%"
            : "—";

    private static int QuotationProgressIndex(string status) =>
        status switch
        {
            "draft" => 0,
            "confirmed" => 1,
            "accepted" => 2,
            _ => -1
        };
}