using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Integrations
{
    private const int MaxEventTypes = 64;

    private const string TableClass = "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:text-left [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected";

    private static readonly string[] EventModuleOrder =
    [
        "Accounting",
        "Inventory",
        "Manufacturing",
        "MasterData",
        "Platform",
        "Procurement",
        "Quality",
        "Sales"
    ];

    private bool _loading = true;
    private bool _busy;
    private string? _busyKey;
    private bool _catalogLoaded;
    private bool _subscriptionsLoaded;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<WebhookSubscription> _subscriptions = [];
    private List<WebhookEventGroup> _eventGroups = [];
    private string _subscriptionSearch = "";
    private string _subscriptionState = "all";

    private bool _formOpen;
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
    private bool _discardConfirmOpen;

    private string? _secret;
    private string? _secretName;
    private string? _secretReason;
    private bool _secretCopied;

    private Guid? _deliveriesId;
    private string _deliveriesName = "";
    private string _deliveryStatus = "";
    private List<WebhookDelivery> _deliveries = [];
    private string _attEntityType = "legal_entity";
    private string _attEntityIdText = "";
    private IBrowserFile? _attFile;
    private List<Attachment> _attItems = [];
    private bool _attBusy;
    private ApiProblem? _attProblem;

    private bool _deliveriesLoading;
    private ApiProblem? _deliveriesProblem;
    private ApiProblem? _deliveriesActionProblem;
    private string? _deliveriesSuccess;

    private readonly Dictionary<Guid, WebhookTestResult> _testResults = [];

    private ElementReference _secretPanel;
    private bool _focusSecret;

    private bool _canManage => Session.HasPermission("platform.integration.manage");

    private int ActiveCount => _subscriptions.Count(subscription => subscription.Active);

    private int InactiveCount => _subscriptions.Count(subscription => !subscription.Active);

    private int AttentionCount => _subscriptions.Sum(subscription => subscription.PendingDeliveries + subscription.FailedDeliveries);

    private int CatalogEventTypeCount => _eventGroups
        .SelectMany(group => group.Types)
        .Distinct(StringComparer.Ordinal)
        .Count();

    private bool HasSubscriptionFilters => _subscriptionSearch.Trim().Length > 0 || _subscriptionState != "all";

    private string SelectedEventSummary => _formAllEvents
        ? UiText.T("All events ({0} current types + future)", CatalogEventTypeCount)
        : UiText.T("{0} of {1} selected", _formEventTypes.Count, MaxEventTypes);

    private bool IsFormDirty =>
        !string.Equals(_formName, _originalName, StringComparison.Ordinal)
        || !string.Equals(_formUrl, _originalUrl, StringComparison.Ordinal)
        || _formActive != _originalActive
        || _formAllEvents != _originalAllEvents
        || !_formEventTypes.SetEquals(_originalEventTypes);

    private List<WebhookSubscription> FilteredSubscriptions =>
        _subscriptions.Where(MatchesSubscription).ToList();

    private List<WebhookEventGroup> FilteredEventGroups
    {
        get
        {
            var query = _eventSearch.Trim();

            if (query.Length == 0)
            {
                return _eventGroups;
            }

            var groups = new List<WebhookEventGroup>();

            foreach (var group in _eventGroups)
            {
                var moduleMatches = ModuleLabel(group.Module).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || group.Module.Contains(query, StringComparison.OrdinalIgnoreCase);
                IReadOnlyList<string> types = moduleMatches
                    ? group.Types
                    : group.Types.Where(eventType =>
                            eventType.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || EventLabel(eventType).Contains(query, StringComparison.OrdinalIgnoreCase))
                        .ToArray();

                if (types.Count > 0)
                {
                    groups.Add(new WebhookEventGroup(group.Module, types));
                }
            }

            return groups;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated || !_canManage)
        {
            _loading = false;
            return;
        }

        await LoadPageAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusSecret)
        {
            _focusSecret = false;
            await JS.InvokeVoidAsync("mwShell.focusPanel", _secretPanel);
        }
    }

    private async Task LoadPageAsync()
    {
        _pageProblem = null;

        var subscriptions = await Api.GetAsync<List<WebhookSubscription>>("webhooks");

        if (subscriptions.Ok && subscriptions.Value is not null)
        {
            ApplySubscriptions(subscriptions.Value);
            _subscriptionsLoaded = true;
        }
        else
        {
            _pageProblem = subscriptions.Problem;
        }

        var events = await Api.GetAsync<List<WebhookEventGroup>>("webhooks/events");

        if (events.Ok && events.Value is not null)
        {
            _eventGroups = events.Value
                .Where(group => group.Types.Count > 0)
                .Select(group => group with
                {
                    Types = group.Types.OrderBy(eventType => eventType, StringComparer.Ordinal).ToArray()
                })
                .OrderBy(group => ModuleRank(group.Module))
                .ThenBy(group => group.Module, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _catalogLoaded = true;
        }
        else
        {
            _pageProblem ??= events.Problem;
        }

        _loading = false;
    }

    private void ApplySubscriptions(IEnumerable<WebhookSubscription> subscriptions)
    {
        _subscriptions = subscriptions
            .OrderBy(subscription => subscription.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(subscription => subscription.Id)
            .ToList();

        if (_deliveriesId is { } deliveriesId
            && _subscriptions.FirstOrDefault(subscription => subscription.Id == deliveriesId) is { } current)
        {
            _deliveriesName = current.Name;
        }
    }

    private void SelectAttachmentFile(InputFileChangeEventArgs args)
    {
        _attFile = args.FileCount > 0 ? args.File : null;
        _attProblem = null;
    }

    private async Task LoadAttachmentsAsync()
    {
        _attProblem = null;

        if (!Guid.TryParse(_attEntityIdText.Trim(), out var entityId))
        {
            _attProblem = new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Enter the entity identifier."), 400, new Dictionary<string, string> { ["entityId"] = UiText.T("A GUID is required.") });
            return;
        }

        _attBusy = true;

        var result = await Api.GetAllAsync<Attachment>(
            $"attachments?entityType={Uri.EscapeDataString(_attEntityType)}&entityId={entityId}");

        _attBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _attProblem = result.Problem;
            _attItems = [];
            return;
        }

        _attItems = result.Value;
    }

    private async Task UploadAttachmentPanelAsync()
    {
        _attProblem = null;

        if (_attFile is null)
        {
            return;
        }

        if (!Guid.TryParse(_attEntityIdText.Trim(), out var entityId))
        {
            _attProblem = new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Enter the entity identifier."), 400, new Dictionary<string, string> { ["entityId"] = UiText.T("A GUID is required.") });
            return;
        }

        _attBusy = true;

        try
        {
            const long limit = 26_214_400;

            if (_attFile.Size > limit)
            {
                _attProblem = new ApiProblem(
                    "WEB_FILE_TOO_LARGE",
                    UiText.T("The file may not exceed 25 MB."),
                    0,
                    new Dictionary<string, string> { ["file"] = UiText.T("At most 25 MB.") });
                return;
            }

            await using var source = _attFile.OpenReadStream(limit);
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer);

            var fields = new Dictionary<string, string>
            {
                ["entityType"] = _attEntityType,
                ["entityId"] = entityId.ToString(),
            };

            if (Session.TenantId is { } tenantId)
            {
                fields["tenantId"] = tenantId.ToString();
            }

            var result = await Api.PostFileAsync<Attachment>(
                "attachments",
                _attFile.Name,
                ContentTypeFor(_attFile),
                buffer.ToArray(),
                fields);

            if (!result.Ok || result.Value is null)
            {
                _attProblem = result.Problem;
                return;
            }

            _attFile = null;
            await LoadAttachmentsAsync();
        }
        catch (IOException)
        {
            _attProblem = new ApiProblem(
                "WEB_FILE_TOO_LARGE",
                UiText.T("The file could not be read within the 25 MB limit."),
                0,
                new Dictionary<string, string>());
        }
        finally
        {
            _attBusy = false;
        }
    }

    private async Task DownloadAttachmentAsync(Attachment attachment)
    {
        _attProblem = null;
        _attBusy = true;

        var result = await Api.GetBytesAsync($"attachments/{attachment.Id}/content");

        _attBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _attProblem = result.Problem;
            return;
        }

        await JS.InvokeVoidAsync(
            "mwShell.downloadBase64",
            attachment.FileName,
            Convert.ToBase64String(result.Value),
            attachment.ContentType);
    }

    private static string ContentTypeFor(IBrowserFile file)
    {
        if (!string.IsNullOrWhiteSpace(file.ContentType))
        {
            return file.ContentType;
        }

        return Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream",
        };
    }

    private async Task RefreshAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _busyKey = "refresh";
        _actionProblem = null;
        _success = null;

        await LoadPageAsync();

        if (_deliveriesId is not null)
        {
            await LoadDeliveriesAsync();
        }

        _busy = false;
        _busyKey = null;
    }

    private void OpenCreate()
    {
        if (_busy || !_catalogLoaded || _formOpen || _deliveriesId is not null)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _formProblem = null;
        _discardConfirmOpen = false;
        _formOpen = true;
        _editingId = null;
        _editingVersion = 0;
        _formName = "";
        _formUrl = "";
        _formActive = true;
        _formAllEvents = false;
        _formEventTypes.Clear();
        _formUnknownEventTypes = [];
        _eventSearch = "";
        _eventLimitNotice = null;
        _collapsedModules = _eventGroups
            .Select(group => group.Module)
            .ToHashSet(StringComparer.Ordinal);
        CaptureOriginals();
    }

    private void OpenEdit(WebhookSubscription subscription)
    {
        if (_busy || !_catalogLoaded || _formOpen || _deliveriesId is not null)
        {
            return;
        }

        var knownTypes = _eventGroups
            .SelectMany(group => group.Types.Select(eventType => $"{group.Module}:{eventType}"))
            .ToHashSet(StringComparer.Ordinal);

        _actionProblem = null;
        _success = null;
        _formProblem = null;
        _discardConfirmOpen = false;
        _formOpen = true;
        _editingId = subscription.Id;
        _editingVersion = subscription.Version;
        _formName = subscription.Name;
        _formUrl = subscription.Url;
        _formActive = subscription.Active;
        _formAllEvents = subscription.EventTypes.Contains("*", StringComparer.Ordinal);
        _formEventTypes = subscription.EventTypes
            .SelectMany(eventType => eventType.Contains(':')
                ? [eventType]
                : _eventGroups.Where(group => group.Types.Contains(eventType))
                    .Select(group => $"{group.Module}:{eventType}"))
            .Where(knownTypes.Contains)
            .ToHashSet(StringComparer.Ordinal);
        _formUnknownEventTypes = subscription.EventTypes
            .Where(eventType => eventType != "*" && (eventType.Contains(':')
                ? !knownTypes.Contains(eventType)
                : !_eventGroups.Any(group => group.Types.Contains(eventType))))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(eventType => eventType, StringComparer.Ordinal)
            .ToArray();
        _eventSearch = "";
        _eventLimitNotice = null;
        _collapsedModules = _eventGroups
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

    private void RequestCloseForm()
    {
        if (_busy)
        {
            return;
        }

        if (IsFormDirty)
        {
            _discardConfirmOpen = true;
            return;
        }

        CloseForm();
    }

    private void CancelDiscard()
    {
        _discardConfirmOpen = false;
    }

    private void ConfirmDiscard()
    {
        _discardConfirmOpen = false;
        CloseForm();
    }

    private void CloseForm()
    {
        _formOpen = false;
        _discardConfirmOpen = false;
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
            _eventLimitNotice = UiText.T("Cannot select all {0} event types because the {1} event type limit is reached. Clear some selections or use All events instead.", ModuleLabel(group.Module), MaxEventTypes);
            return;
        }

        foreach (var eventType in missing.Take(remaining))
        {
            _formEventTypes.Add(eventType);
        }

        _eventLimitNotice = remaining < missing.Length
            ? UiText.T("Selected {0} of {1} remaining {2} event types to stay within the {3} event type limit. Use All events to receive everything.", remaining, missing.Length, ModuleLabel(group.Module), MaxEventTypes)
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
        _actionProblem = null;
        _success = null;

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

            _success = UiText.T("Subscription updated.");
            CloseForm();
            await LoadPageAsync();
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

        ShowSecret(created.Value.Subscription.Name, created.Value.Secret, "created");
        CloseForm();
        await LoadPageAsync();
    }

    private async Task RotateSecretAsync(WebhookSubscription subscription)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        _busyKey = $"rotate:{subscription.Id}";

        var result = await Api.PostAsync<WebhookSecret>($"webhooks/{subscription.Id}/rotate-secret");

        _busy = false;
        _busyKey = null;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        ShowSecret(subscription.Name, result.Value.Secret, "rotated");
        await LoadPageAsync();
    }

    private async Task TestAsync(WebhookSubscription subscription)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        _busyKey = $"test:{subscription.Id}";

        var result = await Api.PostAsync<WebhookTestResult>($"webhooks/{subscription.Id}/test");

        _busy = false;
        _busyKey = null;

        if (!result.Ok || result.Value is null)
        {
            _testResults.Remove(subscription.Id);
            _actionProblem = result.Problem;
            return;
        }

        _testResults[subscription.Id] = result.Value;

        if (result.Value.Success)
        {
            _success = UiText.T("Test delivery succeeded.");
        }

        await LoadPageAsync();

        if (_deliveriesId == subscription.Id)
        {
            await LoadDeliveriesAsync();
        }
    }

    private async Task OpenDeliveriesAsync(WebhookSubscription subscription)
    {
        if (_busy || _formOpen)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _deliveriesId = subscription.Id;
        _deliveriesName = subscription.Name;
        _deliveryStatus = "";
        _deliveries = [];
        _deliveriesProblem = null;
        _deliveriesActionProblem = null;
        _deliveriesSuccess = null;
        _deliveriesLoading = false;

        await LoadDeliveriesAsync();
    }

    private async Task LoadDeliveriesAsync()
    {
        if (_deliveriesId is not { } subscriptionId)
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

        if (_deliveriesId != subscriptionId)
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

    private void CloseDeliveries()
    {
        if (_busy)
        {
            return;
        }

        _deliveriesId = null;
        _deliveriesName = "";
        _deliveryStatus = "";
        _deliveries = [];
        _deliveriesProblem = null;
        _deliveriesActionProblem = null;
        _deliveriesSuccess = null;
        _deliveriesLoading = false;
    }

    private async Task RefreshDeliveriesAsync()
    {
        if (_deliveriesId is null || _deliveriesLoading || _busy)
        {
            return;
        }

        _deliveriesActionProblem = null;
        _deliveriesSuccess = null;
        _deliveriesLoading = true;
        await LoadPageAsync();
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
        if (_busy)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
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

        _success = UiText.T("Delivery queued for retry.");
        _deliveriesSuccess = UiText.T("Delivery queued for retry.");
        await LoadDeliveriesAsync();
        await LoadPageAsync();
    }

    private void ShowSecret(string name, string secret, string reason)
    {
        _secret = secret;
        _secretName = name;
        _secretReason = reason;
        _secretCopied = false;
        _focusSecret = true;
    }

    private void DismissSecret()
    {
        _secret = null;
        _secretName = null;
        _secretReason = null;
        _secretCopied = false;
    }

    private async Task CopySecretAsync()
    {
        if (string.IsNullOrEmpty(_secret))
        {
            return;
        }

        if (!await JS.InvokeAsync<bool>("mwShell.copyText", _secret))
        {
            return;
        }

        _secretCopied = true;
        StateHasChanged();
        await Task.Delay(1600);
        _secretCopied = false;
        StateHasChanged();
    }

    private bool IsBusy(string key) => _busy && string.Equals(_busyKey, key, StringComparison.Ordinal);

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
                || EventLabel(eventType).Contains(query, StringComparison.OrdinalIgnoreCase));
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

    private static bool IsAllEvents(WebhookSubscription subscription) =>
        subscription.EventTypes.Contains("*", StringComparer.Ordinal);

    private static string ModuleLabel(string module) => module switch
    {
        "MasterData" => UiText.T("Master data"),
        _ => Display.Label(module)
    };

    private static string EventLabel(string eventType)
    {
        if (string.IsNullOrWhiteSpace(eventType))
        {
            return "";
        }

        if (eventType == "*")
        {
            return UiText.T("All events");
        }

        if (eventType.Contains(':'))
        {
            eventType = eventType[(eventType.LastIndexOf(':') + 1)..];
        }

        var words = new List<string>();
        var start = 0;

        for (var index = 1; index < eventType.Length; index++)
        {
            var current = eventType[index];
            var previous = eventType[index - 1];
            var nextIsLower = index + 1 < eventType.Length && char.IsLower(eventType[index + 1]);

            if (char.IsUpper(current) && (char.IsLower(previous) || (char.IsUpper(previous) && nextIsLower)))
            {
                words.Add(eventType[start..index]);
                start = index;
            }
        }

        words.Add(eventType[start..]);
        return string.Join(' ', words);
    }

    private static string ModuleControlId(string module) =>
        $"events-module-{new string(module.Where(character => char.IsLetterOrDigit(character)).ToArray()).ToLowerInvariant()}";

    private static int ModuleRank(string module)
    {
        var index = Array.FindIndex(EventModuleOrder, candidate => string.Equals(candidate, module, StringComparison.OrdinalIgnoreCase));

        return index < 0 ? EventModuleOrder.Length : index;
    }

    private static bool IsAwaitingNextAttempt(string status) =>
        string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase);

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

        if (_deliveriesId is { } subscriptionId && delivery.SubscriptionId == subscriptionId)
        {
            var subscription = _subscriptions.FirstOrDefault(x => x.Id == subscriptionId);

            if (subscription is null || !subscription.Active)
            {
                return true;
            }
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

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_VALIDATION_FAILED", detail, 0, new Dictionary<string, string> { [field] = detail });
}
