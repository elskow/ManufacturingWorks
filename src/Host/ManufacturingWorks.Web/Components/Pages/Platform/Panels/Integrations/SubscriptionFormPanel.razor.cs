using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Integrations;

public partial class SubscriptionFormPanel
{
    private const int MaxEventTypes = 64;

    [Parameter] public bool IsOpen { get; set; }

    [Parameter] public int OpenSession { get; set; }

    [Parameter] public WebhookSubscription? Subscription { get; set; }

    [Parameter] public IReadOnlyList<WebhookEventGroup> EventGroups { get; set; } = [];

    [Parameter] public EventCallback OnRequestClose { get; set; }

    [Parameter] public EventCallback OnClosed { get; set; }

    [Parameter] public EventCallback<IntegrationsNotice> OnNotice { get; set; }

    [Parameter] public EventCallback<IntegrationSecretShown> OnSecretShown { get; set; }

    [Parameter] public EventCallback OnReload { get; set; }

    private bool _busy;
    private string? _busyKey;
    private int _session;
    private Guid? _editingId;
    private int _editingVersion;
    private string _formName = "";
    private string _formUrl = "";
    private bool _formActive = true;
    private bool _formAllEvents;
    private HashSet<string> _formEventTypes = new(StringComparer.Ordinal);
    private string[] _formUnknownEventTypes = [];
    private ApiProblem? _formProblem;
    private string _eventSearch = "";
    private string? _eventLimitNotice;
    private HashSet<string> _collapsedModules = new(StringComparer.Ordinal);
    private string _originalName = "";
    private string _originalUrl = "";
    private bool _originalActive = true;
    private bool _originalAllEvents;
    private HashSet<string> _originalEventTypes = new(StringComparer.Ordinal);

    public bool HasUnsavedChanges => IsFormDirty;

    public bool IsSaving => _busy;

    private int CatalogEventTypeCount => EventGroups
        .SelectMany(group => group.Types)
        .Distinct(StringComparer.Ordinal)
        .Count();

    private string SelectedEventSummary => _formAllEvents
        ? UiText.T("All events ({0} current types + future)", CatalogEventTypeCount)
        : UiText.T("{0} of {1} selected", _formEventTypes.Count, MaxEventTypes);

    private bool IsFormDirty =>
        !string.Equals(_formName, _originalName, StringComparison.Ordinal)
        || !string.Equals(_formUrl, _originalUrl, StringComparison.Ordinal)
        || _formActive != _originalActive
        || _formAllEvents != _originalAllEvents
        || !_formEventTypes.SetEquals(_originalEventTypes);

    private List<WebhookEventGroup> FilteredEventGroups
    {
        get
        {
            var query = _eventSearch.Trim();

            if (query.Length == 0)
            {
                return EventGroups.ToList();
            }

            var groups = new List<WebhookEventGroup>();

            foreach (var group in EventGroups)
            {
                var moduleMatches = IntegrationWebhookHelpers.ModuleLabel(group.Module).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || group.Module.Contains(query, StringComparison.OrdinalIgnoreCase);
                IReadOnlyList<string> types = moduleMatches
                    ? group.Types
                    : group.Types.Where(eventType =>
                            eventType.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || IntegrationWebhookHelpers.EventLabel(eventType).Contains(query, StringComparison.OrdinalIgnoreCase))
                        .ToArray();

                if (types.Count > 0)
                {
                    groups.Add(new WebhookEventGroup(group.Module, types));
                }
            }

            return groups;
        }
    }

    protected override void OnParametersSet()
    {
        if (IsOpen && OpenSession != _session)
        {
            _session = OpenSession;
            Initialize(Subscription);
        }
        else if (!IsOpen && _session != 0)
        {
            _session = 0;
            ResetForm();
        }
    }

    private void Initialize(WebhookSubscription? subscription)
    {
        _formProblem = null;
        _eventSearch = "";
        _eventLimitNotice = null;

        if (subscription is null)
        {
            _editingId = null;
            _editingVersion = 0;
            _formName = "";
            _formUrl = "";
            _formActive = true;
            _formAllEvents = false;
            _formEventTypes.Clear();
            _formUnknownEventTypes = [];
            _collapsedModules = EventGroups
                .Select(group => group.Module)
                .ToHashSet(StringComparer.Ordinal);
            CaptureOriginals();
            return;
        }

        var knownTypes = EventGroups
            .SelectMany(group => group.Types.Select(eventType => $"{group.Module}:{eventType}"))
            .ToHashSet(StringComparer.Ordinal);

        _editingId = subscription.Id;
        _editingVersion = subscription.Version;
        _formName = subscription.Name;
        _formUrl = subscription.Url;
        _formActive = subscription.Active;
        _formAllEvents = subscription.EventTypes.Contains("*", StringComparer.Ordinal);
        _formEventTypes = subscription.EventTypes
            .SelectMany(eventType => eventType.Contains(':')
                ? [eventType]
                : EventGroups.Where(group => group.Types.Contains(eventType))
                    .Select(group => $"{group.Module}:{eventType}"))
            .Where(knownTypes.Contains)
            .ToHashSet(StringComparer.Ordinal);
        _formUnknownEventTypes = subscription.EventTypes
            .Where(eventType => eventType != "*" && (eventType.Contains(':')
                ? !knownTypes.Contains(eventType)
                : !EventGroups.Any(group => group.Types.Contains(eventType))))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(eventType => eventType, StringComparer.Ordinal)
            .ToArray();
        _collapsedModules = EventGroups
            .Where(group => !group.Types.Any(eventType => _formEventTypes.Contains($"{group.Module}:{eventType}")))
            .Select(group => group.Module)
            .ToHashSet(StringComparer.Ordinal);
        CaptureOriginals();
    }

    private void CaptureOriginals()
    {
        _originalName = _formName;
        _originalUrl = _formUrl;
        _originalActive = _formActive;
        _originalAllEvents = _formAllEvents;
        _originalEventTypes = new HashSet<string>(_formEventTypes, StringComparer.Ordinal);
    }

    private async Task RequestClose()
    {
        if (_busy)
        {
            return;
        }

        await OnRequestClose.InvokeAsync();
    }

    private void ResetForm()
    {
        _editingId = null;
        _editingVersion = 0;
        _formProblem = null;
        _eventSearch = "";
        _eventLimitNotice = null;
        _collapsedModules.Clear();
        _formName = "";
        _formUrl = "";
        _formActive = true;
        _formAllEvents = false;
        _formEventTypes.Clear();
        _formUnknownEventTypes = [];
        _originalName = "";
        _originalUrl = "";
        _originalActive = true;
        _originalAllEvents = false;
        _originalEventTypes.Clear();
    }

    private void OnNameChanged() => ClearFormField("name");

    private void OnUrlChanged() => ClearFormField("url");

    private void OnActiveChanged() => ClearFormField("active");

    private void AllEventsChanged()
    {
        _eventLimitNotice = null;
        ClearFormField("eventTypes");
    }

    private void EventSearchChanged()
    {
        if (_eventSearch.Trim().Length > 0)
        {
            _collapsedModules.Clear();
        }
    }

    private void ToggleModule(string module)
    {
        if (!_collapsedModules.Remove(module))
        {
            _collapsedModules.Add(module);
        }
    }

    private bool IsModuleExpanded(string module) => !_collapsedModules.Contains(module);

    private bool CanSelectModule(WebhookEventGroup group) =>
        !_formAllEvents && !_busy && group.Types.Any(eventType => !_formEventTypes.Contains($"{group.Module}:{eventType}"));

    private bool CanClearModule(WebhookEventGroup group) =>
        !_formAllEvents && !_busy && group.Types.Any(eventType => _formEventTypes.Contains($"{group.Module}:{eventType}"));

    private void SetEventType(string eventType, bool selected)
    {
        if (_formAllEvents || _busy)
        {
            return;
        }

        if (selected)
        {
            if (_formEventTypes.Count >= MaxEventTypes && !_formEventTypes.Contains(eventType))
            {
                _eventLimitNotice = UiText.T("Selection limit reached. Clear an event type before choosing another, or use All events instead.");
                return;
            }

            _formEventTypes.Add(eventType);
        }
        else
        {
            _formEventTypes.Remove(eventType);
        }

        _eventLimitNotice = null;
        ClearFormField("eventTypes");
    }

    private void SelectModule(WebhookEventGroup group, bool selected)
    {
        if (_formAllEvents || _busy)
        {
            return;
        }

        if (!selected)
        {
            foreach (var eventType in group.Types)
            {
                _formEventTypes.Remove($"{group.Module}:{eventType}");
            }

            _eventLimitNotice = null;
            ClearFormField("eventTypes");
            return;
        }

        var missing = group.Types
            .Select(eventType => $"{group.Module}:{eventType}")
            .Where(eventType => !_formEventTypes.Contains(eventType))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (missing.Length == 0)
        {
            return;
        }

        var remaining = MaxEventTypes - _formEventTypes.Count;

        if (remaining <= 0)
        {
            _eventLimitNotice = UiText.T("Cannot select all {0} event types because the {1} event type limit is reached. Clear some selections or use All events instead.", IntegrationWebhookHelpers.ModuleLabel(group.Module), MaxEventTypes);
            return;
        }

        foreach (var eventType in missing.Take(remaining))
        {
            _formEventTypes.Add(eventType);
        }

        _eventLimitNotice = remaining < missing.Length
            ? UiText.T("Selected {0} of {1} remaining {2} event types to stay within the {3} event type limit. Use All events to receive everything.", remaining, missing.Length, IntegrationWebhookHelpers.ModuleLabel(group.Module), MaxEventTypes)
            : null;
        ClearFormField("eventTypes");
    }

    private void UseAllEvents()
    {
        if (_busy)
        {
            return;
        }

        _formAllEvents = true;
        _eventLimitNotice = null;
        ClearFormField("eventTypes");
    }

    private async Task SaveAsync()
    {
        if (_busy)
        {
            return;
        }

        _formProblem = null;
        await OnNotice.InvokeAsync(new IntegrationsNotice(null, null));

        var name = _formName.Trim();
        var url = _formUrl.Trim();

        if (name.Length == 0)
        {
            _formProblem = Missing("name", UiText.T("Enter a name for the subscription."));
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || parsed.Host.Length == 0
            || parsed.UserInfo.Length > 0)
        {
            _formProblem = Missing("url", UiText.T("Enter an absolute HTTP or HTTPS destination URL without credentials."));
            return;
        }

        var eventTypes = _formAllEvents
            ? new[] { "*" }
            : _formEventTypes
                .OrderBy(eventType => eventType, StringComparer.Ordinal)
                .ToArray();

        if (eventTypes.Length == 0)
        {
            _formProblem = Missing("eventTypes", UiText.T("Choose at least one event type or select All events."));
            return;
        }

        _busy = true;
        _busyKey = "save";

        if (_editingId is { } subscriptionId)
        {
            var result = await Api.PatchAsync<WebhookSubscription>(
                $"webhooks/{subscriptionId}",
                new { name, url, eventTypes, active = _formActive },
                _editingVersion);

            _busy = false;
            _busyKey = null;

            if (!result.Ok || result.Value is null)
            {
                _formProblem = result.Problem;
                return;
            }

            await OnNotice.InvokeAsync(new IntegrationsNotice(null, UiText.T("Subscription updated.")));
            await OnClosed.InvokeAsync();
            await OnReload.InvokeAsync();
            return;
        }

        var created = await Api.PostAsync<WebhookSubscriptionCreated>(
            "webhooks",
            new { name, url, eventTypes, active = _formActive });

        _busy = false;
        _busyKey = null;

        if (!created.Ok || created.Value is null)
        {
            _formProblem = created.Problem;
            return;
        }

        await OnSecretShown.InvokeAsync(new IntegrationSecretShown(created.Value.Subscription.Name, created.Value.Secret, "created"));
        await OnClosed.InvokeAsync();
        await OnReload.InvokeAsync();
    }

    private bool IsBusy(string key) => _busy && string.Equals(_busyKey, key, StringComparison.Ordinal);

    private string? FieldProblem(string field)
    {
        var problem = _formProblem;

        if (problem is null || !problem.Fields.TryGetValue(field, out var message) || string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        return message;
    }

    private void ClearFormField(string field)
    {
        var problem = _formProblem;

        if (problem is null || !problem.Fields.ContainsKey(field))
        {
            return;
        }

        var fields = problem.Fields
            .Where(pair => !string.Equals(pair.Key, field, StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        _formProblem = fields.Count == 0 && problem.Code == "WEB_VALIDATION_FAILED"
            ? null
            : new ApiProblem(problem.Code, problem.Detail, problem.Status, fields);
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_VALIDATION_FAILED", detail, 0, new Dictionary<string, string> { [field] = detail });
}
