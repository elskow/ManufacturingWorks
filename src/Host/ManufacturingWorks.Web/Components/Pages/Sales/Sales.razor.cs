using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales;

public partial class Sales
{
    [Parameter] public string? Section { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "order")]
    public Guid? OrderPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "source")]
    public Guid? SourceQuotationPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "quotation")]
    public Guid? QuotationPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "delivery")]
    public Guid? DeliveryDetailPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    private static readonly string[] KnownSections =
    [
        "quotations", "orders", "deliveries", "returns", "invoices",
    ];

    private bool _loading = true;
    private ApiProblem? _pageProblem;
    private List<LegalEntity> _entities = [];
    private Guid? _entityId;
    private int _refreshVersion;

    private string? CurrentSection => Section is null
        ? null
        : KnownSections.FirstOrDefault(x => string.Equals(x, Section, StringComparison.OrdinalIgnoreCase));

    private bool IsSection(string name) => CurrentSection == name;

    private string EntityCurrency =>
        _entities.FirstOrDefault(x => x.Id == _entityId)?.BaseCurrency ?? "USD";

    private string EntityTimezone =>
        _entities.FirstOrDefault(x => x.Id == _entityId)?.TimeZone ?? "";

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            _loading = false;
            return;
        }

        _entities = entities.Value;
        _entityId = EntityPreselect is { } preselected && _entities.Any(x => x.Id == preselected && x.Status == "active")
            ? preselected
            : await Scope.ResolveAsync(_entities);
        Scope.Remember(_entityId);
        _loading = false;
    }

    protected override void OnParametersSet()
    {
        if (_loading || !Session.IsAuthenticated)
        {
            return;
        }

        if (EntityPreselect is { } preselected && preselected != _entityId && _entities.Any(x => x.Id == preselected && x.Status == "active"))
        {
            _entityId = preselected;
            Scope.Remember(_entityId);
        }
    }

    private Task EntityChangedAsync()
    {
        Scope.Remember(_entityId);
        _pageProblem = null;

        if (_entityId is { } entityId)
        {
            Nav.NavigateTo($"/sales{(CurrentSection is null ? string.Empty : "/" + CurrentSection)}?entity={entityId}", replace: true);
        }

        return Task.CompletedTask;
    }

    private Task RefreshEntityAsync()
    {
        _refreshVersion++;
        return Task.CompletedTask;
    }
}
