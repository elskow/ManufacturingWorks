using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting;

public partial class Accounting
{
    [Parameter] public string? Section { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "journal")]
    public Guid? JournalPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "document")]
    public Guid? DocumentPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;
    [Inject] private SessionStore Session { get; set; } = default!;
    [Inject] private WorkspaceScope Scope { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;

    private static readonly string[] KnownSections =
    [
        "accounts", "posting-rules", "periods", "journals",
        "customer-invoices", "customer-credit-notes", "supplier-invoices", "supplier-notes", "supplier-payments",
        "customer-receipts", "payment-instructions", "bank-statements", "fixed-assets", "tax-invoices",
    ];

    private string? CurrentSection => Section is null
        ? null
        : KnownSections.FirstOrDefault(x => string.Equals(x, Section, StringComparison.OrdinalIgnoreCase));

    private bool IsSection(string name) => CurrentSection == name;

    private bool _loading = true;
    private ApiProblem? _pageProblem;
    private List<LegalEntity> _entities = [];
    private Guid? _entityId;

    private bool _canRead => Session.HasPermission("accounting.read");

    private string EntityCurrency =>
        _entities.FirstOrDefault(x => x.Id == _entityId)?.BaseCurrency ?? "";

    private string EntityLabel =>
        _entities.FirstOrDefault(x => x.Id == _entityId) is { } entity
            ? $"{entity.Code} · {entity.Name}"
            : "";

    protected override async Task OnInitializedAsync()
    {
        if (!RendererInfo.IsInteractive || !Session.IsAuthenticated)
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
        var active = _entities.Where(x => x.Status == "active").ToList();

        if (active.Count > 0)
        {
            var requested = EntityPreselect is { } preselect && active.Any(entity => entity.Id == preselect)
                ? EntityPreselect
                : null;
            _entityId = requested ?? await Scope.ResolveAsync(active);

            if (_entityId is { } resolved)
            {
                Scope.Remember(resolved);
            }
        }

        _loading = false;

        if (_entityId is { } selected && EntityPreselect != selected)
        {
            NavigateToEntity(selected);
        }
    }

    private void EntityChanged()
    {
        if (_entityId is not { } entityId)
        {
            return;
        }

        Scope.Remember(entityId);
        NavigateToEntity(entityId);
    }

    private void NavigateToEntity(Guid entityId)
    {
        var path = new Uri(Nav.Uri).AbsolutePath;
        Nav.NavigateTo($"{path}?entity={entityId}", replace: true);
    }
}
