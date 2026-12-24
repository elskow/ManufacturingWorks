using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class DocumentSeriesPage
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    private static readonly string[] Modules =
    [
        "Inventory",
        "Procurement",
        "Sales",
        "Manufacturing",
        "Accounting",
        "Quality",
        "Platform",
        "MasterData",
        "Reporting",
    ];

    private static readonly string[] DocumentTypeSuggestions =
    [
        "purchase_order",
        "purchase_requisition",
        "goods_receipt",
        "sales_order",
        "quotation",
        "delivery",
        "production_order",
        "journal_entry",
        "supplier_invoice",
        "customer_invoice",
        "payment",
        "receipt",
        "supplier_note",
        "customer_credit_note",
    ];

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private string? _entityNote;

    private List<LegalEntity> _entities = [];
    private List<DocumentSeries> _series = [];
    private Guid? _entityId;

    private string _module = "Procurement";
    private string _documentType = "purchase_order";
    private string _year = DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture);
    private string _prefix = "";
    private bool _financial;

    private DocumentSeries? _created;
    private Guid? _editingId;
    private int _editingVersion;
    private string _editPrefix = "";
    private string _editNextNumber = "";

    private bool _canManage => Session.HasPermission("platform.series.manage");

    private LegalEntity? SelectedEntity => _entities.FirstOrDefault(x => x.Id == _entityId);

    private IReadOnlyList<Guid> EntityChoices
    {
        get
        {
            var active = _entities
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => x.Id)
                .ToList();

            if (active.Count > 0)
            {
                return active;
            }

            var withSeries = _series.Select(x => x.LegalEntityId).Distinct().OrderBy(x => x).ToList();

            return withSeries.Count > 0
                ? withSeries
                : _entities.OrderBy(x => x.Code, StringComparer.Ordinal).Select(x => x.Id).ToList();
        }
    }

    private IReadOnlyList<DocumentSeries> FilteredSeries =>
        _entityId is { } entityId
            ? _series
                .Where(x => x.LegalEntityId == entityId)
                .OrderBy(x => x.Module, StringComparer.Ordinal)
                .ThenBy(x => x.DocumentType, StringComparer.Ordinal)
                .ThenByDescending(x => x.Year)
                .ToList()
            : [];

    private IReadOnlyList<string> ModuleOptions =>
        _series
            .Select(x => x.Module)
            .Concat(Modules)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<string> DocumentTypes =>
        _series
            .Select(x => x.DocumentType)
            .Concat(DocumentTypeSuggestions)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated || !_canManage)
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
            _entityNote = entities.Problem?.Detail ?? UiText.T("Legal entities could not be loaded; choose an entity from the existing series.");
        }

        var series = await Api.GetAllAsync<DocumentSeries>("document-series");

        if (!series.Ok || series.Value is null)
        {
            _pageProblem = series.Problem;
            _series = [];
        }
        else
        {
            _series = series.Value.ToList();
        }

        if (_entityId is null || !EntityChoices.Contains(_entityId.Value))
        {
            _entityId = await Scope.ResolveAsync(_entities) ?? EntityChoices.FirstOrDefault();
        }

        if (_entityId is null && EntityChoices.Count > 0)
        {
            _entityId = EntityChoices[0];
        }
    }

    private void EntityChanged()
    {
        _actionProblem = null;
        _success = null;
        _created = null;
        Scope.Remember(_entityId);
    }

    private async Task CreateAsync()
    {
        _actionProblem = null;
        _success = null;
        _created = null;

        if (_entityId is not { } entityId)
        {
            _actionProblem = FieldProblem("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        var module = _module.Trim();

        if (module.Length is 0 or > 48)
        {
            _actionProblem = FieldProblem("module", UiText.T("Choose a module."));
            return;
        }

        var documentType = _documentType.Trim();

        if (documentType.Length is 0 or > 64)
        {
            _actionProblem = FieldProblem("documentType", UiText.T("Enter a document type of at most 64 characters."));
            return;
        }

        if (!int.TryParse(_year.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || year is < 2000 or > 9999)
        {
            _actionProblem = FieldProblem("year", UiText.T("Enter a valid year between 2000 and 9999."));
            return;
        }

        var prefix = _prefix.Trim().ToUpperInvariant();

        if (prefix.Length is < 1 or > 8 || !prefix.All(char.IsAsciiLetterOrDigit))
        {
            _actionProblem = FieldProblem("prefix", UiText.T("Enter an uppercase prefix of 1 to 8 letters or digits."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<DocumentSeries>(
            "document-series",
            new
            {
                legalEntityId = entityId,
                module,
                documentType,
                year,
                prefix,
                financial = _financial,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _created = result.Value;
        _success = UiText.T("Series {0} created for {1} · {2} in {3}.", result.Value.Prefix, result.Value.Module, result.Value.DocumentType, result.Value.Year);
        _prefix = "";

        var refreshed = await Api.GetAllAsync<DocumentSeries>("document-series");

        if (refreshed.Ok && refreshed.Value is not null)
        {
            _series = refreshed.Value.ToList();
        }
    }

    private void OpenEdit(DocumentSeries series)
    {
        _actionProblem = null;
        _success = null;
        _editingId = series.Id;
        _editingVersion = series.Version;
        _editPrefix = series.Prefix;
        _editNextNumber = series.NextNumber.ToString(CultureInfo.InvariantCulture);
    }

    private void CancelEdit()
    {
        _editingId = null;
        _actionProblem = null;
    }

    private async Task SaveEditAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_editingId is not { } seriesId)
        {
            return;
        }

        var prefix = _editPrefix.Trim().ToUpperInvariant();

        if (prefix.Length is < 1 or > 8 || !prefix.All(char.IsAsciiLetterOrDigit))
        {
            _actionProblem = FieldProblem("prefix", UiText.T("Enter an uppercase prefix of 1 to 8 letters or digits."));
            return;
        }

        if (!int.TryParse(_editNextNumber.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var nextNumber)
            || nextNumber < 1)
        {
            _actionProblem = FieldProblem("nextNumber", UiText.T("Enter the next number, at least 1."));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<DocumentSeries>(
            $"document-series/{seriesId}",
            new { prefix, nextNumber },
            _editingVersion);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Series {0} updated; next document is {1}.", result.Value.Prefix, NextDocumentPreview(result.Value));
        _editingId = null;

        var refreshed = await Api.GetAllAsync<DocumentSeries>("document-series");

        if (refreshed.Ok && refreshed.Value is not null)
        {
            _series = refreshed.Value.ToList();
        }
    }

    private string EntityLabel(Guid entityId)
    {
        var entity = _entities.FirstOrDefault(x => x.Id == entityId);
        return entity is null ? entityId.ToString()[..8] : $"{entity.Code} · {entity.Name} ({entity.BaseCurrency})";
    }

    private static string NextDocumentPreview(DocumentSeries series) =>
        $"{series.Prefix}-{series.Year:D4}-{series.NextNumber:D8}";

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
