using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Integrations;

public partial class DeliveriesPanel
{
    [Parameter] public Guid? SubscriptionId { get; set; }

    [Parameter] public string SubscriptionName { get; set; } = "";

    [Parameter] public bool SubscriptionIsActive { get; set; }

    [Parameter] public int ReloadToken { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<IntegrationsNotice> OnNotice { get; set; }

    [Parameter] public EventCallback OnReload { get; set; }

    private Guid? _openedId;
    private int _reloadToken;
    private string _deliveryStatus = "";
    private List<WebhookDelivery> _deliveries = [];
    private bool _busy;
    private string? _busyKey;
    private bool _deliveriesLoading;
    private ApiProblem? _deliveriesProblem;
    private ApiProblem? _deliveriesActionProblem;
    private string? _deliveriesSuccess;

    private bool IsBusyNow => Busy || _busy;

    protected override async Task OnParametersSetAsync()
    {
        if (SubscriptionId != _openedId)
        {
            _openedId = SubscriptionId;
            _reloadToken = ReloadToken;
            ResetDeliveries();

            if (SubscriptionId is not null)
            {
                await LoadDeliveriesAsync();
            }
        }
        else if (SubscriptionId is not null && ReloadToken != _reloadToken)
        {
            _reloadToken = ReloadToken;
            await LoadDeliveriesAsync();
        }
    }

    private void ResetDeliveries()
    {
        _busy = false;
        _busyKey = null;
        _deliveryStatus = "";
        _deliveries = [];
        _deliveriesProblem = null;
        _deliveriesActionProblem = null;
        _deliveriesSuccess = null;
        _deliveriesLoading = false;
    }

    private async Task Close()
    {
        if (IsBusyNow)
        {
            return;
        }

        await OnClose.InvokeAsync();
    }

    private async Task LoadDeliveriesAsync()
    {
        if (SubscriptionId is not { } subscriptionId)
        {
            return;
        }

        _deliveriesLoading = true;
        _deliveriesProblem = null;

        var path = $"webhooks/{subscriptionId}/deliveries?limit=50";

        if (_deliveryStatus.Length > 0)
        {
            path += $"&status={Uri.EscapeDataString(_deliveryStatus)}";
        }

        var result = await Api.GetAsync<List<WebhookDelivery>>(path);

        if (_openedId != subscriptionId)
        {
            _deliveriesLoading = false;
            return;
        }

        _deliveriesLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _deliveriesProblem = result.Problem;
            _deliveries = [];
            return;
        }

        _deliveries = result.Value.ToList();
    }

    private async Task RefreshDeliveriesAsync()
    {
        if (SubscriptionId is null || _deliveriesLoading || IsBusyNow)
        {
            return;
        }

        _deliveriesActionProblem = null;
        _deliveriesSuccess = null;
        _deliveriesLoading = true;
        await OnReload.InvokeAsync();
        await LoadDeliveriesAsync();
    }

    private async Task DeliveryStatusChangedAsync()
    {
        _deliveriesActionProblem = null;
        _deliveriesSuccess = null;
        await LoadDeliveriesAsync();
    }

    private async Task RetryAsync(WebhookDelivery delivery)
    {
        if (IsBusyNow)
        {
            return;
        }

        await OnNotice.InvokeAsync(new IntegrationsNotice(null, null));
        _deliveriesActionProblem = null;
        _deliveriesSuccess = null;
        _busy = true;
        _busyKey = $"retry:{delivery.Id}";

        var result = await Api.PostAsync<WebhookDelivery>($"webhook-deliveries/{delivery.Id}/retry");

        _busy = false;
        _busyKey = null;

        if (!result.Ok || result.Value is null)
        {
            _deliveriesActionProblem = result.Problem;
            return;
        }

        await OnNotice.InvokeAsync(new IntegrationsNotice(null, UiText.T("Delivery queued for retry.")));
        _deliveriesSuccess = UiText.T("Delivery queued for retry.");
        await LoadDeliveriesAsync();
        await OnReload.InvokeAsync();
    }

    private bool IsBusy(string key) => _busy && string.Equals(_busyKey, key, StringComparison.Ordinal);

    private bool IsDeliveryDisabled(WebhookDelivery delivery)
    {
        if (string.Equals(delivery.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(delivery.LastError)
            && (delivery.LastError.Contains("subscription is inactive", StringComparison.OrdinalIgnoreCase)
                || delivery.LastError.Contains("subscription no longer exists", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (SubscriptionId is { } subscriptionId && delivery.SubscriptionId == subscriptionId && !SubscriptionIsActive)
        {
            return true;
        }

        return false;
    }

    private bool IsRetryingDelivery(WebhookDelivery delivery) =>
        string.Equals(delivery.Status, "pending", StringComparison.OrdinalIgnoreCase)
        && delivery.Attempts > 0;

    private string DeliveryStatusLabel(WebhookDelivery delivery) =>
        IsDeliveryDisabled(delivery)
            ? UiText.T("Disabled")
            : IsRetryingDelivery(delivery)
                ? UiText.T("Retrying")
                : Display.Label(delivery.Status);

    private string DeliveryBadgeClass(WebhookDelivery delivery)
    {
        if (IsDeliveryDisabled(delivery))
        {
            return Display.BadgeToneClass("muted");
        }

        return delivery.Status?.ToLowerInvariant() switch
        {
            "succeeded" => Display.BadgeToneClass("ok"),
            "pending" => Display.BadgeToneClass("warn"),
            "failed" => Display.BadgeToneClass("danger"),
            _ => Display.BadgeToneClass("muted")
        };
    }

    private bool CanRetry(WebhookDelivery delivery) =>
        string.Equals(delivery.Status, "failed", StringComparison.OrdinalIgnoreCase)
        && !IsDeliveryDisabled(delivery);
}
