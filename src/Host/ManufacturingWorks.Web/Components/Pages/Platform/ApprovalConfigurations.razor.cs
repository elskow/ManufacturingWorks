using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class ApprovalConfigurations
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    private static readonly string[] KnownDocumentTypes =
    [
        "purchase_order",
        "purchase_requisition",
        "sales_order",
        "stock_adjustment",
        "cycle_count",
    ];

    private static readonly (string Code, string Label)[] ApproverRoles =
    [
        ("tenant-admin", "Tenant administrator"),
        ("procurement-buyer", "Procurement buyer"),
        ("procurement-manager", "Procurement manager"),
        ("production-planner", "Production planner"),
        ("shop-floor", "Shop floor"),
        ("quality-inspector", "Quality inspector"),
        ("quality-manager", "Quality manager"),
        ("sales-representative", "Sales representative"),
        ("sales-manager", "Sales manager"),
        ("accountant", "Accountant"),
        ("controller", "Controller"),
        ("viewer", "Viewer"),
    ];

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private string? _entityNote;

    private List<LegalEntity> _entities = [];
    private Guid? _entityId;
    private List<ApprovalConfiguration> _configurations = [];
    private List<ApprovalBand> _bands = [];

    private string _bandDocumentType = "purchase_order";
    private string _bandMinAmount = "";
    private string _bandEffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _bandSteps = "procurement-manager, controller";

    private string _documentType = "purchase_order";
    private string _threshold = "";
    private string _approverRole = "procurement-manager";
    private string _effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private bool _segregationRequired = true;

    private string _previewDocumentType = "purchase_order";
    private string _previewAmount = "";
    private string _previewDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string? _previewSummary;
    private string? _previewDetail;
    private bool _previewRequiresApproval;
    private bool _previewHasDecision;

    private bool _canConfigure => Session.HasPermission("platform.approval.configure");

    private LegalEntity? SelectedEntity => _entities.FirstOrDefault(x => x.Id == _entityId);

    private IReadOnlyList<LegalEntity> ActiveEntities =>
        _entities.Where(x => x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal).ToList();

    private IReadOnlyList<ApprovalConfiguration> OrderedConfigurations =>
        _configurations
            .OrderBy(x => x.DocumentType, StringComparer.Ordinal)
            .ThenByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.CreatedAt)
            .ToList();

    private IReadOnlyList<string> DocumentTypeOptions =>
        _configurations
            .Select(x => x.DocumentType)
            .Concat(KnownDocumentTypes)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated || !_canConfigure)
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
        _entityNote = null;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (entities.Ok && entities.Value is not null)
        {
            _entities = entities.Value.ToList();
        }
        else
        {
            _entities = [];
            _entityNote = entities.Problem?.Detail ?? UiText.T("Legal entities could not be loaded; choose an entity from the existing approval configurations.");
        }

        if (_entityId is null || _entities.All(x => x.Id != _entityId))
        {
            _entityId = await Scope.ResolveAsync(_entities.Where(x => x.Status == "active").ToList());
        }

        if (_entityId is null && _configurations.Count > 0)
        {
            _entityId = _configurations[0].LegalEntityId;
        }

        if (_entityId is { } entityId)
        {
            await LoadConfigurationsAsync(entityId);
        }
    }

    private async Task LoadConfigurationsAsync(Guid entityId)
    {
        _pageProblem = null;
        var result = await Api.GetAllAsync<ApprovalConfiguration>($"approval-configurations?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            _configurations = [];
            return;
        }

        _configurations = result.Value.ToList();

        var bands = await Api.GetAllAsync<ApprovalBand>($"approval-bands?legalEntityId={entityId}");

        if (!bands.Ok || bands.Value is null)
        {
            _pageProblem = bands.Problem;
            _bands = [];
            return;
        }

        _bands = bands.Value
            .OrderBy(x => x.DocumentType, StringComparer.Ordinal)
            .ThenBy(x => x.MinAmount)
            .ToList();
    }

    private async Task CreateBandAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_entityId is not { } entityId)
        {
            _actionProblem = FieldProblem("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        if (!decimal.TryParse(_bandMinAmount.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var minAmount)
            || minAmount < 0)
        {
            _actionProblem = FieldProblem("minAmount", UiText.T("Enter a minimum amount of zero or more."));
            return;
        }

        if (!DateOnly.TryParseExact(_bandEffectiveFrom.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            _actionProblem = FieldProblem("effectiveFrom", UiText.T("Enter a valid effective date."));
            return;
        }

        var steps = _bandSteps
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        if (steps.Count is 0 or > 5)
        {
            _actionProblem = FieldProblem("steps", UiText.T("Enter one to five approver roles separated by commas, in decision order."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<ApprovalBand>(
            "approval-bands",
            new
            {
                legalEntityId = entityId,
                documentType = _bandDocumentType.Trim(),
                minAmount,
                effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                steps,
            });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Approval band for {0} from {1} recorded.", _bandDocumentType.Trim(), minAmount.ToString("0.0000", CultureInfo.InvariantCulture));
        _bandMinAmount = "";
        await LoadConfigurationsAsync(entityId);
    }

    private async Task EntityChangedAsync()
    {
        _success = null;
        _actionProblem = null;
        _previewHasDecision = false;
        Scope.Remember(_entityId);

        if (_entityId is { } entityId)
        {
            await LoadConfigurationsAsync(entityId);
        }
        else
        {
            _configurations = [];
            _bands = [];
        }
    }

    private async Task SaveAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_entityId is not { } entityId)
        {
            _actionProblem = FieldProblem("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        var documentType = _documentType.Trim().ToLowerInvariant();

        if (documentType.Length is 0 or > 64)
        {
            _actionProblem = FieldProblem("documentType", UiText.T("Enter a document type of at most 64 characters."));
            return;
        }

        if (!decimal.TryParse(_threshold.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var threshold)
            || threshold < 0m
            || decimal.Round(threshold, 4) != threshold)
        {
            _actionProblem = FieldProblem("threshold", UiText.T("Enter a non-negative threshold with at most four decimal places."));
            return;
        }

        var approverRole = _approverRole.Trim();

        if (approverRole.Length == 0)
        {
            _actionProblem = FieldProblem("approverRoleCode", UiText.T("Choose an approver role."));
            return;
        }

        if (!DateOnly.TryParseExact(_effectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            _actionProblem = FieldProblem("effectiveFrom", UiText.T("Choose an effective-from date."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<ApprovalConfiguration>(
            "approval-configurations",
            new
            {
                legalEntityId = entityId,
                documentType,
                threshold,
                approverRoleCode = approverRole,
                effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                segregationRequired = _segregationRequired,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Approval configuration saved: {0} requires {1} at {2} and above, effective {3}.", result.Value.DocumentType, RoleLabel(result.Value.ApproverRoleCode), result.Value.Threshold.ToString("0.####", CultureInfo.InvariantCulture), result.Value.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await LoadConfigurationsAsync(entityId);
    }

    private Task Preview()
    {
        _actionProblem = null;
        _previewHasDecision = false;
        _previewSummary = null;
        _previewDetail = null;

        var documentType = _previewDocumentType.Trim().ToLowerInvariant();

        if (documentType.Length == 0)
        {
            _actionProblem = FieldProblem("previewDocumentType", UiText.T("Enter a document type to preview."));
            return Task.CompletedTask;
        }

        if (!decimal.TryParse(_previewAmount.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rawAmount)
            || rawAmount < 0m)
        {
            _actionProblem = FieldProblem("previewAmount", UiText.T("Enter an amount of zero or more."));
            return Task.CompletedTask;
        }

        if (!DateOnly.TryParseExact(_previewDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            _actionProblem = FieldProblem("previewDate", UiText.T("Choose a document date."));
            return Task.CompletedTask;
        }

        var amount = decimal.Round(rawAmount, 4, MidpointRounding.AwayFromZero);
        var configuration = _configurations
            .Where(x => string.Equals(x.DocumentType, documentType, StringComparison.OrdinalIgnoreCase)
                && x.EffectiveFrom <= date)
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefault();

        _previewHasDecision = true;

        if (configuration is null)
        {
            _previewRequiresApproval = false;
            _previewSummary = UiText.T("No configuration applies on this date.");
            _previewDetail = UiText.T("{0} with amount {1} on {2} has no effective rule, so it does not require approval.", documentType, amount.ToString("0.0000", CultureInfo.InvariantCulture), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            return Task.CompletedTask;
        }

        _previewRequiresApproval = amount >= configuration.Threshold;
        var role = RoleLabel(configuration.ApproverRoleCode);
        _previewSummary = _previewRequiresApproval
            ? UiText.T("Approval required · {0}", role)
            : UiText.T("Approval not required");
        _previewDetail = _previewRequiresApproval
            ? UiText.T("{0} at {1} meets the threshold {2} of configuration effective {3}. Approver: {4}. Segregation required: {5}; configuration is {6}.", documentType, amount.ToString("0.0000", CultureInfo.InvariantCulture), configuration.Threshold.ToString("0.####", CultureInfo.InvariantCulture), configuration.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), role, UiText.T(configuration.SegregationRequired ? "yes" : "no"), UiText.T(configuration.IsActive ? "active" : "inactive"))
            : UiText.T("{0} at {1} is below the threshold {2} of configuration effective {3}. Approver when triggered: {4}. Segregation required: {5}; configuration is {6}.", documentType, amount.ToString("0.0000", CultureInfo.InvariantCulture), configuration.Threshold.ToString("0.####", CultureInfo.InvariantCulture), configuration.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), role, UiText.T(configuration.SegregationRequired ? "yes" : "no"), UiText.T(configuration.IsActive ? "active" : "inactive"));
        return Task.CompletedTask;
    }

    private string EntityLabel(Guid entityId)
    {
        var entity = _entities.FirstOrDefault(x => x.Id == entityId);
        return entity is null ? entityId.ToString()[..8] : $"{entity.Code} · {entity.Name}";
    }

    private static string RoleLabel(string roleCode)
    {
        var label = ApproverRoles
            .Where(x => string.Equals(x.Code, roleCode, StringComparison.Ordinal))
            .Select(x => x.Label)
            .FirstOrDefault();

        return string.IsNullOrWhiteSpace(label) ? roleCode : $"{UiText.T(label)} ({roleCode})";
    }

    private static string ActiveClass(bool active) =>
        active
            ? "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-success-line bg-success-bg text-success"
            : "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-line bg-surface-2 text-muted";

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
