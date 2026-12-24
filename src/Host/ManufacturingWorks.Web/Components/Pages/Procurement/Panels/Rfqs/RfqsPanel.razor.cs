using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Rfqs;

public partial class RfqsPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<LegalEntity> _entities = [];
    private List<BusinessPartner> _suppliers = [];
    private List<Item> _items = [];
    private List<PurchaseRequisition> _requisitions = [];
    private List<Rfq> _rfqs = [];

    private RfqComparison? _rfqComparison;

    private bool _canRequisitionManage => Session.HasPermission("procurement.requisition.manage");

    private IEnumerable<BusinessPartner> Suppliers =>
        _suppliers.Where(x => x.IsActive && x.IsSupplier).OrderBy(x => x.Code, StringComparer.Ordinal);

    private List<PurchaseRequisition> ApprovedRequisitions =>
        _requisitions.Where(x => x.Status == "approved").OrderByDescending(x => x.RequiredDate).ToList();

    private string EntityCurrency =>
        _entities.FirstOrDefault(x => x.Id == EntityId)?.BaseCurrency ?? "";

    protected override async Task OnInitializedAsync()
    {
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");
        var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");
        var items = await Api.GetAllAsync<Item>("items");
        var requisitions = await Api.GetAllAsync<PurchaseRequisition>($"purchase-requisitions?legalEntityId={EntityId}");
        var rfqs = await Api.GetAllAsync<Rfq>($"rfqs?legalEntityId={EntityId}");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        if (!partners.Ok || partners.Value is null)
        {
            _pageProblem = partners.Problem;
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!requisitions.Ok || requisitions.Value is null)
        {
            _pageProblem = requisitions.Problem;
            return;
        }

        if (!rfqs.Ok || rfqs.Value is null)
        {
            _pageProblem = rfqs.Problem;
            return;
        }

        _entities = entities.Value;
        _suppliers = partners.Value;
        _items = items.Value;
        _requisitions = requisitions.Value;
        _rfqs = rfqs.Value.OrderByDescending(x => x.CreatedAt).ToList();
    }

    private async Task LoadAsync()
    {
        var entityId = EntityId;
        _pageProblem = null;
        _rfqComparison = null;

        var rfqs = await Api.GetAllAsync<Rfq>($"rfqs?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!rfqs.Ok || rfqs.Value is null)
        {
            _pageProblem = rfqs.Problem;
            return;
        }

        _rfqs = rfqs.Value.OrderByDescending(x => x.CreatedAt).ToList();
    }

    private async Task LoadComparisonAsync(Rfq rfq)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.GetAsync<RfqComparison>($"rfqs/{rfq.Id}/comparison");

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _rfqComparison = result.Value;
    }

    private async Task CloseRfqAsync(Rfq rfq)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Rfq>($"rfqs/{rfq.Id}/close", new { }, ifMatch: rfq.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("RFQ {0} closed.", result.Value.DocumentNumber);
        await LoadAsync();
    }

    private async Task RfqCreatedAsync(Rfq rfq)
    {
        _success = UiText.T("RFQ {0} issued.", rfq.DocumentNumber);
        await LoadAsync();
    }

    private async Task QuotationRecordedAsync()
    {
        _success = UiText.T("Supplier quotation recorded.");
        await LoadAsync();
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string SupplierLabel(Guid supplierId)
    {
        var supplier = _suppliers.FirstOrDefault(x => x.Id == supplierId);
        return supplier is null ? ShortId(supplierId) : $"{supplier.Code} · {supplier.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
