using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class Categories
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<ItemCategory> _categories = [];

    private string _newCode = "";
    private string _newName = "";
    private Guid? _newParentId;
    private string _newTracking = "none";
    private string _newReceiptStatus = "available";

    private ItemCategory? _editing;
    private string _editName = "";
    private Guid? _editParentId;
    private string _editTracking = "none";
    private string _editReceiptStatus = "available";

    private bool _canManage => Session.HasPermission("masterdata.category.manage");

    private IReadOnlyList<ItemCategory> ParentOptions =>
        _categories
            .Where(x => x.IsActive && x.Id != _editing?.Id)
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

        var categories = await Api.GetAllAsync<ItemCategory>("item-categories");

        if (!categories.Ok || categories.Value is null)
        {
            _pageProblem = categories.Problem;
            return;
        }

        _categories = categories.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
    }

    private async Task CreateAsync()
    {
        _actionProblem = null;
        _success = null;

        var code = _newCode.Trim();
        var name = _newName.Trim();

        if (code.Length == 0)
        {
            _actionProblem = FieldProblem("code", UiText.T("Enter a category code."));
            return;
        }

        if (name.Length == 0)
        {
            _actionProblem = FieldProblem("name", UiText.T("Enter a category name."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<ItemCategory>(
            "item-categories",
            new
            {
                code,
                name,
                parentCategoryId = _newParentId,
                defaultTrackingPolicy = _newTracking,
                defaultReceiptStockStatus = _newReceiptStatus,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Category {0} created.", result.Value.Code);
        _newCode = "";
        _newName = "";
        _newParentId = null;
        _newTracking = "none";
        _newReceiptStatus = "available";
        await LoadAsync();
    }

    private void StartEdit(ItemCategory category)
    {
        _actionProblem = null;
        _success = null;
        _editing = category;
        _editName = category.Name;
        _editParentId = category.ParentCategoryId;
        _editTracking = category.DefaultTrackingPolicy;
        _editReceiptStatus = category.DefaultReceiptStockStatus;
    }

    private void CancelEdit()
    {
        _editing = null;
        _actionProblem = null;
    }

    private async Task SaveEditAsync()
    {
        if (_editing is not { } category)
        {
            return;
        }

        _actionProblem = null;
        _success = null;

        var name = _editName.Trim();

        if (name.Length == 0)
        {
            _actionProblem = FieldProblem("name", UiText.T("Enter a category name."));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<ItemCategory>(
            $"item-categories/{category.Id}",
            new
            {
                name,
                parentCategoryId = ApiNull.Guid(_editParentId),
                defaultTrackingPolicy = _editTracking,
                defaultReceiptStockStatus = _editReceiptStatus,
            },
            category.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Category {0} updated.", result.Value.Code);
        _editing = null;
        await LoadAsync();
    }

    private async Task DeactivateAsync(ItemCategory category)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<ItemCategory>(
            $"item-categories/{category.Id}/deactivate",
            new { },
            ifMatch: category.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Category {0} deactivated.", result.Value.Code);

        if (_editing?.Id == category.Id)
        {
            _editing = null;
        }

        await LoadAsync();
    }

    private string ParentLabel(Guid? parentId) =>
        parentId is { } id
            ? _categories.FirstOrDefault(x => x.Id == id)?.Code ?? id.ToString()[..8]
            : UiText.T("Top level");

    private static string TrackingLabel(string policy) => policy switch
    {
        "lot" => UiText.T("Lot"),
        "serial" => UiText.T("Serial"),
        _ => UiText.T("No tracking"),
    };

    private static string ReceiptStatusLabel(string status) => status switch
    {
        "quality_hold" => UiText.T("Quality hold"),
        _ => UiText.T("Available"),
    };

    private static string StatusClass(bool active) =>
        active
            ? "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-success-line bg-success-bg text-success"
            : "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-line bg-surface-2 text-muted";

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
