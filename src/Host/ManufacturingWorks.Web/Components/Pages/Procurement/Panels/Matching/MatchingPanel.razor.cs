using Blazicons;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Matching;

public partial class MatchingPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public Guid? InvoicePreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _info;
    private string? _success;
    private bool _loading;
    private Guid? _selectedInvoiceId;
    private MatchResult? _matchResult;
    private List<SupplierInvoice> _invoices = [];
    private List<Item> _items = [];
    private readonly Dictionary<Guid, string> _clearReasons = [];
    private readonly HashSet<Guid> _clearingLines = [];
    private Guid? _preselectApplied;

    private bool _canMatch => Session.HasPermission("procurement.read");

    private bool _canOverride => Session.HasPermission("procurement.match.override");

    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (!_canMatch)
        {
            return;
        }

        _pageProblem = null;
        _loading = true;

        var items = await Api.GetAllAsync<Item>("items");
        var invoices = await Api.GetAllAsync<SupplierInvoice>($"supplier-invoices?legalEntityId={EntityId}");

        _loading = false;

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        _items = items.Value;

        if (!invoices.Ok || invoices.Value is null)
        {
            _pageProblem = invoices.Problem;
            return;
        }

        _invoices = invoices.Value;

        if (InvoicePreselect is { } preselect && _preselectApplied != preselect)
        {
            _preselectApplied = preselect;
            _selectedInvoice = _invoices.FirstOrDefault(invoice => invoice.Id == preselect);

            if (_selectedInvoice is not null)
            {
                _selectedInvoiceId = _selectedInvoice.Id;
            }
        }

        if (_selectedInvoiceId is { } invoiceId && _invoices.Any(x => x.Id == invoiceId))
        {
            await LoadMatchAsync(invoiceId);
        }
        else
        {
            _selectedInvoiceId = null;
            _matchResult = null;
        }
    }

    private async Task SelectInvoiceAsync(SupplierInvoice invoice)
    {
        _selectedInvoiceId = invoice.Id;
        _selectedInvoice = invoice;
        _success = null;
        await LoadMatchAsync(invoice.Id);
    }

    private SupplierInvoice? _selectedInvoice;

    private async Task LoadMatchAsync(Guid supplierInvoiceId)
    {
        _actionProblem = null;
        _info = null;
        _matchResult = null;
        _loading = true;

        var result = await Api.GetAsync<MatchResult>($"supplier-invoices/{supplierInvoiceId}/match-result");

        _loading = false;

        if (!result.Ok || result.Value is null)
        {
            if (result.Status == 404)
            {
                _info = UiText.T("No match result exists for this supplier invoice yet. Matching is evaluated and persisted when the invoice is posted.");
                return;
            }

            _actionProblem = result.Problem;
            return;
        }

        _matchResult = result.Value;
    }

    private async Task RefreshAsync()
    {
        await LoadAsync();
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? "—" : id.Value.ToString()[..8];

    private static string MatchBadgeClass(string status) =>
        status is "matched" or "passed"
            ? "border-success-line bg-success-bg text-success"
            : "border-danger-line bg-danger-bg text-danger-text";

    private string ActorLabel(Guid? userId) =>
        userId is null
            ? "—"
            : userId == Session.UserId
                ? UiText.T("You")
                : ShortId(userId);

    private string ClearReason(Guid lineId) => _clearReasons.GetValueOrDefault(lineId, "");

    private void OnClearReasonInput(Guid lineId, ChangeEventArgs args) =>
        _clearReasons[lineId] = args.Value?.ToString() ?? "";

    private bool IsClearing(Guid lineId) => _clearingLines.Contains(lineId);

    private async Task ClearExceptionAsync(MatchResultLine line)
    {
        _actionProblem = null;
        _success = null;

        if (!_canOverride)
        {
            _actionProblem = new ApiProblem(
                "PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN",
                UiText.T("Clearing a match exception requires procurement.match.override at this legal entity."),
                403,
                new Dictionary<string, string>());
            return;
        }

        var reason = ClearReason(line.Id).Trim();

        if (reason.Length == 0)
        {
            _actionProblem = new ApiProblem(
                "PROCUREMENT_MATCH_OVERRIDE_REASON_REQUIRED",
                UiText.T("Enter a reason before clearing the match exception."),
                422,
                new Dictionary<string, string> { ["reason"] = UiText.T("Required.") });
            return;
        }

        if (_matchResult is not { } match || !_clearingLines.Add(line.Id))
        {
            return;
        }

        try
        {
            var result = await Api.PostAsync<MatchResult>(
                $"supplier-invoices/{match.SupplierInvoiceId}/match-result/clear",
                new { lines = new[] { new { lineId = line.Id, reason } } });

            if (!result.Ok || result.Value is null)
            {
                _actionProblem = result.Problem;
                return;
            }

            _matchResult = result.Value;
            _clearReasons.Remove(line.Id);
            _success = UiText.T("Cleared the match exception for {0}.", ItemLabel(line.ItemId));
        }
        finally
        {
            _clearingLines.Remove(line.Id);
        }
    }
}
