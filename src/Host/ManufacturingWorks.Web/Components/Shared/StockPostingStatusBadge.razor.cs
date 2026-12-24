using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class StockPostingStatusBadge
{
    [Parameter] public Guid? PostingId { get; set; }
    [Parameter] public Guid? LegalEntityId { get; set; }
    [Parameter] public string? DocumentNumber { get; set; }

    private StockPostingStatus? _status;
    private string? _loadedKey;

    private string StatusLabel => _status?.AccountingStatus switch
    {
        "pending" => UiText.T("Accounting pending"),
        "failed" => UiText.T("Accounting failed"),
        "posted" => UiText.T("Accounting posted"),
        _ => UiText.T("No accounting effect"),
    };

    private string StatusClass => _status?.AccountingStatus switch
    {
        "pending" => "border-warn-line bg-warn-bg text-warn-text",
        "failed" => "border-error-line bg-error-bg text-error-text",
        "posted" => "border-success-line bg-success-bg text-success",
        _ => "border-line bg-surface-2 text-muted",
    };

    private string Title => _status?.AccountingCode is { Length: > 0 } code
        ? UiText.T("Accounting status {0}: {1}", _status.AccountingStatus, code)
        : UiText.T("Accounting status {0}", _status?.AccountingStatus ?? UiText.T("unavailable"));

    protected override async Task OnParametersSetAsync()
    {
        var key = $"{PostingId}|{LegalEntityId}|{DocumentNumber}";
        if (key == _loadedKey)
        {
            return;
        }

        _loadedKey = key;
        _status = null;

        if (PostingId is { } postingId)
        {
            var result = await Api.GetAsync<StockPostingStatus>($"stock-postings/{postingId}");
            _status = result.Ok ? result.Value : null;
            return;
        }

        if (LegalEntityId is not { } entityId || string.IsNullOrWhiteSpace(DocumentNumber))
        {
            return;
        }

        var page = await Api.GetAsync<Page<StockPostingStatus>>(
            $"stock-postings?legalEntityId={entityId}&documentNumber={Uri.EscapeDataString(DocumentNumber)}&limit=1");
        _status = page.Ok && page.Value is { Items.Count: > 0 } ? page.Value.Items[0] : null;
    }
}
