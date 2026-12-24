using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Certificates;

public partial class CertificatesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Parameter] public Guid? InspectionPreselect { get; set; }

    [Parameter] public Guid? CertificatePreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private Guid? _loadedEntityId;
    private Guid? _inspectionFilterId;
    private Guid? _appliedInspectionPreselect;
    private Guid? _appliedCertificatePreselect;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _formProblem;
    private string? _success;
    private List<CertificateOfAnalysis> _certificates = [];
    private List<Inspection> _inspections = [];
    private List<Item> _items = [];
    private List<LotView> _lots = [];
    private string _statusFilter = "";
    private string _search = "";
    private Guid? _selectedId;
    private bool _showCreate;
    private Guid? _createInspectionId;
    private Guid? _createLotId;
    private bool _showVoid;
    private CertificateOfAnalysis? _voiding;
    private string _voidReason = "";

    private bool _canIssue => Session.HasPermission("quality.certificate.issue");

    private List<Inspection> PassedInspections =>
        _inspections
            .Where(x => x.Status == "passed")
            .OrderByDescending(x => x.CompletedAt)
            .ThenByDescending(x => x.InspectionNumber, StringComparer.Ordinal)
            .ToList();

    private Inspection? SelectedCreateInspection =>
        _createInspectionId is { } inspectionId
            ? _inspections.FirstOrDefault(x => x.Id == inspectionId)
            : null;

    private IReadOnlyList<LotView> CreateLots
    {
        get
        {
            if (SelectedCreateInspection is not { } inspection)
            {
                return [];
            }

            if (inspection.LotId is { } inspectionLot)
            {
                return _lots.Where(x => x.Id == inspectionLot).ToList();
            }

            return _lots
                .Where(x => x.ItemId == inspection.ItemId)
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ToList();
        }
    }

    private CertificateOfAnalysis? SelectedCertificate =>
        _selectedId is { } id ? _certificates.FirstOrDefault(x => x.Id == id) : null;

    private List<CertificateOfAnalysis> FilteredCertificates
    {
        get
        {
            var query = _search.Trim();

            if (query.Length == 0)
            {
                return _certificates;
            }

            return _certificates
                .Where(certificate => MatchesCertificate(certificate, query))
                .ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId != _loadedEntityId)
        {
            _loadedEntityId = EntityId;
            _loading = true;
            _pageProblem = null;
            _actionProblem = null;
            _formProblem = null;
            _success = null;
            _certificates = [];
            _inspections = [];
            _items = [];
            _lots = [];
            _statusFilter = "";
            _search = "";
            _selectedId = null;
            _showCreate = false;
            _showVoid = false;
            _voiding = null;
            _appliedCertificatePreselect = null;
            _inspectionFilterId = InspectionPreselect;
            _appliedInspectionPreselect = InspectionPreselect;

            if (EntityId is not null)
            {
                await LoadAsync();
            }

            _loading = false;
        }
        else if (InspectionPreselect != _appliedInspectionPreselect)
        {
            _appliedInspectionPreselect = InspectionPreselect;
            _inspectionFilterId = InspectionPreselect;

            if (EntityId is not null)
            {
                await ReloadAsync();
            }
        }

        ApplyPreselect();
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var query = $"quality/certificates?legalEntityId={entityId}";

        if (_inspectionFilterId is { } inspectionId)
        {
            query += $"&inspectionId={inspectionId}";
        }

        if (!string.IsNullOrWhiteSpace(_statusFilter))
        {
            query += $"&status={Uri.EscapeDataString(_statusFilter)}";
        }

        var certificates = await Api.GetAllAsync<CertificateOfAnalysis>(query);
        var inspections = await Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entityId}");
        var items = await Api.GetAllAsync<Item>("items");
        var lots = await Api.GetAllAsync<LotView>("lots");

        if (EntityId != entityId)
        {
            return;
        }

        if (!certificates.Ok || certificates.Value is null)
        {
            _pageProblem = certificates.Problem;
            _certificates = [];
            return;
        }

        if (!inspections.Ok || inspections.Value is null)
        {
            _pageProblem = inspections.Problem;
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!lots.Ok || lots.Value is null)
        {
            _pageProblem = lots.Problem;
            return;
        }

        _certificates = certificates.Value.OrderByDescending(x => x.CreatedAt).ToList();
        _inspections = inspections.Value.OrderByDescending(x => x.CompletedAt).ThenBy(x => x.InspectionNumber, StringComparer.Ordinal).ToList();
        _items = items.Value;
        _lots = lots.Value;

        if (_selectedId is { } selectedId && _certificates.All(x => x.Id != selectedId))
        {
            _selectedId = null;
        }
    }

    private async Task ReloadAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _actionProblem = null;

        try
        {
            await LoadAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    private void ApplyPreselect()
    {
        if (!Active
            || CertificatePreselect is not { } certificateId
            || _appliedCertificatePreselect == certificateId
            || _certificates.Count == 0)
        {
            return;
        }

        if (_certificates.Any(x => x.Id == certificateId))
        {
            _appliedCertificatePreselect = certificateId;
            _selectedId = certificateId;
        }
    }

    private void SelectCertificate(CertificateOfAnalysis certificate) =>
        _selectedId = _selectedId == certificate.Id ? null : certificate.Id;

    private async Task ClearInspectionFilterAsync()
    {
        _inspectionFilterId = null;
        _appliedInspectionPreselect = null;
        await ReloadAsync();
    }

    private void StartCreate()
    {
        _showCreate = true;
        _formProblem = null;
        _actionProblem = null;
        _success = null;
        _createInspectionId = PassedInspections.FirstOrDefault()?.Id;
        _createLotId = SelectedCreateInspection?.LotId;
    }

    private void CloseCreate()
    {
        if (_busy)
        {
            return;
        }

        _showCreate = false;
        _formProblem = null;
    }

    private void CreateInspectionChanged()
    {
        _formProblem = null;
        _createLotId = SelectedCreateInspection?.LotId;
    }

    private async Task CreateAsync()
    {
        if (_busy)
        {
            return;
        }

        _formProblem = null;

        if (_createInspectionId is not { } inspectionId
            || _inspections.FirstOrDefault(x => x.Id == inspectionId) is not { } inspection)
        {
            _formProblem = QualitySupport.Missing("inspectionId", UiText.T("Choose a passed inspection."));
            return;
        }

        var lotId = _createLotId ?? inspection.LotId;

        if (lotId is not { } chosenLot || !CreateLots.Any(x => x.Id == chosenLot))
        {
            _formProblem = QualitySupport.Missing("lotId", UiText.T("Choose a lot for the inspection item."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<CertificateOfAnalysis>(
            $"inspections/{inspectionId}/certificates",
            new { lotId = chosenLot });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _showCreate = false;
        _selectedId = result.Value.Id;
        _success = UiText.T("Draft certificate created for {0}.", result.Value.Snapshot.InspectionNumber);
        await LoadAsync();
        ApplyPreselect();
    }

    private async Task IssueAsync(CertificateOfAnalysis certificate)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _actionProblem = null;
        _success = null;

        try
        {
            var result = await Api.PostAsync<CertificateOfAnalysis>(
                $"quality/certificates/{certificate.Id}/issue",
                null,
                ifMatch: certificate.Version);

            if (!result.Ok || result.Value is null)
            {
                _actionProblem = result.Problem;
                return;
            }

            _selectedId = result.Value.Id;
            _success = UiText.T("Issued certificate {0} for {1}.", result.Value.Number, result.Value.Snapshot.InspectionNumber);
            await LoadAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    private void StartVoid(CertificateOfAnalysis certificate)
    {
        _showVoid = true;
        _voiding = certificate;
        _voidReason = "";
        _formProblem = null;
        _actionProblem = null;
        _success = null;
    }

    private void CloseVoid()
    {
        if (_busy)
        {
            return;
        }

        _showVoid = false;
        _voiding = null;
        _formProblem = null;
    }

    private async Task VoidAsync()
    {
        if (_busy || _voiding is not { } certificate)
        {
            return;
        }

        _formProblem = null;

        if (string.IsNullOrWhiteSpace(_voidReason))
        {
            _formProblem = QualitySupport.Missing("reason", UiText.T("Enter a reason for voiding the certificate."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<CertificateOfAnalysis>(
            $"quality/certificates/{certificate.Id}/void",
            new { reason = _voidReason.Trim() },
            ifMatch: certificate.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _showVoid = false;
        _voiding = null;
        _selectedId = result.Value.Id;
        _success = UiText.T("Voided certificate {0}.", certificate.Number ?? UiText.T("draft"));
        await LoadAsync();
    }

    private async Task PrintAsync(CertificateOfAnalysis certificate)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _actionProblem = null;
        _success = null;

        try
        {
            var result = await Api.GetBytesAsync($"quality/certificates/{certificate.Id}/document");

            if (!result.Ok || result.Value is null)
            {
                _actionProblem = result.Problem;
                return;
            }

            var html = Encoding.UTF8.GetString(result.Value);
            var opened = await JS.InvokeAsync<bool>("mwShell.printHtml", html);

            if (!opened)
            {
                _actionProblem = new ApiProblem(
                    "WEB_PRINT_BLOCKED",
                    UiText.T("The browser blocked the print window. Allow pop-ups and try again."),
                    0,
                    new Dictionary<string, string>());
                return;
            }

            _success = UiText.T("Opened printable document for {0}.", certificate.Number ?? UiText.T("draft certificate"));
        }
        finally
        {
            _busy = false;
        }
    }

    private static bool MatchesCertificate(CertificateOfAnalysis certificate, string query) =>
        (certificate.Number?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || certificate.Snapshot.InspectionNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || certificate.Snapshot.ItemCode.Contains(query, StringComparison.OrdinalIgnoreCase)
        || certificate.Snapshot.ItemName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || (certificate.Snapshot.LotCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || Display.Label(certificate.Status).Contains(query, StringComparison.OrdinalIgnoreCase);
}
