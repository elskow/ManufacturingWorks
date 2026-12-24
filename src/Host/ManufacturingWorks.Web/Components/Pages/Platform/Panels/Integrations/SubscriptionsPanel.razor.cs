using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Integrations;

public partial class SubscriptionsPanel
{
    [Parameter] public IReadOnlyList<WebhookSubscription> Subscriptions { get; set; } = [];

    [Parameter] public bool SubscriptionsLoaded { get; set; }

    [Parameter] public bool CatalogLoaded { get; set; }

    [Parameter] public IReadOnlyList<WebhookEventGroup> EventGroups { get; set; } = [];

    [Parameter] public IReadOnlyDictionary<Guid, WebhookTestResult> TestResults { get; set; } = new Dictionary<Guid, WebhookTestResult>();

    [Parameter] public bool Busy { get; set; }

    [Parameter] public string? BusyKey { get; set; }

    [Parameter] public bool CanCreate { get; set; }

    [Parameter] public EventCallback OnCreate { get; set; }

    [Parameter] public EventCallback<WebhookSubscription> OnEdit { get; set; }

    [Parameter] public EventCallback<WebhookSubscription> OnTest { get; set; }

    [Parameter] public EventCallback<WebhookSubscription> OnRotateSecret { get; set; }

    [Parameter] public EventCallback<WebhookSubscription> OnOpenDeliveries { get; set; }

    private string _subscriptionSearch = "";
    private string _subscriptionState = "all";

    private int ActiveCount => Subscriptions.Count(subscription => subscription.Active);

    private int InactiveCount => Subscriptions.Count(subscription => !subscription.Active);

    private int AttentionCount => Subscriptions.Sum(subscription => subscription.PendingDeliveries + subscription.FailedDeliveries);

    private int CatalogEventTypeCount => EventGroups
        .SelectMany(group => group.Types)
        .Distinct(StringComparer.Ordinal)
        .Count();

    private bool HasSubscriptionFilters => _subscriptionSearch.Trim().Length > 0 || _subscriptionState != "all";

    private List<WebhookSubscription> FilteredSubscriptions =>
        Subscriptions.Where(MatchesSubscription).ToList();

    private bool IsBusy(string key) => Busy && string.Equals(BusyKey, key, StringComparison.Ordinal);

    private bool MatchesSubscription(WebhookSubscription subscription)
    {
        if (_subscriptionState == "active" && !subscription.Active)
        {
            return false;
        }

        if (_subscriptionState == "inactive" && subscription.Active)
        {
            return false;
        }

        var query = _subscriptionSearch.Trim();

        if (query.Length == 0)
        {
            return true;
        }

        return subscription.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || subscription.Url.Contains(query, StringComparison.OrdinalIgnoreCase)
            || subscription.EventTypes.Any(eventType =>
                eventType.Contains(query, StringComparison.OrdinalIgnoreCase)
                || IntegrationWebhookHelpers.EventLabel(eventType).Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void SetSubscriptionState(string state)
    {
        _subscriptionState = state;
    }

    private void ClearSubscriptionFilters()
    {
        _subscriptionSearch = "";
        _subscriptionState = "all";
    }

    private string StateFilterClass(string state) =>
        $"inline-flex items-center justify-center gap-1 min-h-control max-sm:min-h-11 rounded-control border px-3 text-xs font-semibold leading-[1.2] transition-colors cursor-pointer {(_subscriptionState == state ? "border-accent bg-accent-soft text-accent-hover" : "border-line bg-surface text-muted hover:bg-surface-2")}";
}
