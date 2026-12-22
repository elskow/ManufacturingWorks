using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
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
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;

    private const string EntityStorageKey = "mw-accounting-entity";

    private static readonly string[] KnownSections =
    [
        "accounts", "posting-rules", "periods", "journals",
        "customer-invoices", "customer-credit-notes", "supplier-invoices", "supplier-notes", "supplier-payments",
        "customer-receipts", "bank-statements", "fixed-assets", "tax-invoices",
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
        _entityId = await ResolveInitialEntityAsync();
        _loading = false;

        if (_entityId is { } resolved)
        {
            await RememberEntityAsync(resolved, syncUrl: EntityPreselect != resolved);
        }
    }

    private async Task<Guid?> ResolveInitialEntityAsync()
    {
        var active = _entities.Where(x => x.Status == "active").ToList();

        if (active.Count == 0)
        {
            return null;
        }

        var storedRaw = await JS.InvokeAsync<string?>("mwScope.get", EntityStorageKey);
        Guid? stored = Guid.TryParse(storedRaw, out var parsed) ? parsed : null;
        var candidates = new Guid?[] { EntityPreselect, stored, Scope.Resolve(_entities) }
            .Where(id => id is { } candidate && active.Any(entity => entity.Id == candidate))
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        foreach (var candidate in candidates)
        {
            if (await HasAccountingDataAsync(candidate))
            {
                return candidate;
            }
        }

        foreach (var entity in active)
        {
            if (await HasAccountingDataAsync(entity.Id))
            {
                return entity.Id;
            }
        }

        Guid? fallback = candidates.Count > 0 ? candidates[0] : null;
        return fallback ?? active[0].Id;
    }

    private async Task<bool> HasAccountingDataAsync(Guid entityId)
    {
        var result = await Api.GetAsync<Page<Account>>($"accounts?legalEntityId={entityId}&limit=1");
        return result.Ok && result.Value is { Items.Count: > 0 };
    }

    private async Task RememberEntityAsync(Guid entityId, bool syncUrl)
    {
        Scope.Remember(entityId);
        await JS.InvokeVoidAsync("mwScope.set", EntityStorageKey, entityId.ToString());

        if (!syncUrl)
        {
            return;
        }

        var path = new Uri(Nav.Uri).AbsolutePath;
        Nav.NavigateTo($"{path}?entity={entityId}", replace: true);
    }

    private async Task EntityChangedAsync()
    {
        if (_entityId is { } entityId)
        {
            await RememberEntityAsync(entityId, syncUrl: true);
        }
    }
}
