using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory;

public partial class StockPostings
{
    [Inject] private ApiClient Api { get; set; } = default!;
    [Inject] private SessionStore Session { get; set; } = default!;
    [Inject] private WorkspaceScope Scope { get; set; } = default!;
    [SupplyParameterFromQuery(Name = "entity")] public Guid? EntityPreselect { get; set; }
    [SupplyParameterFromQuery(Name = "document")] public string? DocumentPreselect { get; set; }

    private List<LegalEntity> _entities = [];
    private List<StockPostingStatus> _postings = [];
    private Guid? _entityId;
    private string _status = "";
    private string _documentNumber = "";
    private bool _loading = true;
    private bool _retrying;
    private ApiProblem? _problem;
    private string? _success;

    private bool CanRetry => Session.HasPermission("inventory.stock.post");

    protected override async Task OnInitializedAsync()
    {
        if (EntityPreselect is not null)
        {
            _entityId = EntityPreselect;
        }

        _documentNumber = DocumentPreselect ?? "";

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");
        _entities = entities.Ok && entities.Value is not null
            ? entities.Value.Where(x => x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal).ToList()
            : [];

        if (_entityId is null)
        {
            _entityId = Scope.LegalEntityId is { } scoped && _entities.Any(x => x.Id == scoped)
                ? scoped
                : _entities.FirstOrDefault()?.Id;
        }

        await LoadAsync();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        _problem = null;
        _success = null;
        if (_entityId is not { } entityId)
        {
            _postings = [];
            return;
        }

        Scope.Remember(entityId);
        var path = $"stock-postings?legalEntityId={entityId}";
        if (!string.IsNullOrWhiteSpace(_status))
        {
            path += $"&accountingStatus={Uri.EscapeDataString(_status)}";
        }

        if (!string.IsNullOrWhiteSpace(_documentNumber))
        {
            path += $"&documentNumber={Uri.EscapeDataString(_documentNumber.Trim())}";
        }

        var result = await Api.GetAllAsync<StockPostingStatus>(path);
        if (result.Ok && result.Value is not null)
        {
            _postings = result.Value.OrderByDescending(x => x.PostedAt).ToList();
        }
        else
        {
            _postings = [];
            _problem = result.Problem;
        }
    }

    private async Task RetryAsync(StockPostingStatus posting)
    {
        _retrying = true;
        _problem = null;
        _success = null;
        var result = await Api.PostAsync<StockPostingStatus>(
            $"stock-postings/{posting.PostingId}/retry",
            null,
            Guid.NewGuid().ToString("N"));
        if (result.Ok)
        {
            _success = UiText.T("Retry completed for {0}.", posting.DocumentNumber);
            await LoadAsync();
        }
        else
        {
            _problem = result.Problem;
        }

        _retrying = false;
    }

    private static string StatusClass(string status) => status switch
    {
        "pending" => "border-warn-line bg-warn-bg text-warn-text",
        "failed" => "border-error-line bg-error-bg text-error-text",
        "posted" => "border-success-line bg-success-bg text-success",
        _ => "border-line bg-surface-2 text-muted",
    };
}
