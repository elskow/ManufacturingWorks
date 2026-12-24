using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using ManufacturingWorks.Web;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Components.Layout;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Components.Pages.Platform.Panels.Integrations;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public sealed record IntegrationsNotice(ApiProblem? Problem, string? Message);

public sealed record IntegrationSecretShown(string Name, string Secret, string Reason);

public partial class Integrations
{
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

    private bool _formOpen;
    private WebhookSubscription? _editingSubscription;
    private int _formSession;
    private bool _discardConfirmOpen;
    private SubscriptionFormPanel? _subscriptionForm;

    private string? _secret;
    private string? _secretName;
    private string? _secretReason;
    private bool _secretCopied;

    private Guid? _deliveriesId;
    private string _deliveriesName = "";
    private int _deliveriesReloadToken;

    private readonly Dictionary<Guid, WebhookTestResult> _testResults = [];

    private ElementReference _secretPanel;
    private bool _focusSecret;

    private bool _canManage => Session.HasPermission("platform.integration.manage");

    private bool CanCreate => !_busy && !_loading && _catalogLoaded && !_formOpen;

    private bool DeliveriesSubscriptionActive =>
        _deliveriesId is { } deliveriesId
        && _subscriptions.FirstOrDefault(subscription => subscription.Id == deliveriesId)?.Active == true;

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
            _deliveriesReloadToken++;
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
        _discardConfirmOpen = false;
        _formOpen = true;
        _editingSubscription = null;
        _formSession++;
    }

    private void OpenEdit(WebhookSubscription subscription)
    {
        if (_busy || !_catalogLoaded || _formOpen || _deliveriesId is not null)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _discardConfirmOpen = false;
        _formOpen = true;
        _editingSubscription = subscription;
        _formSession++;
    }

    private void RequestCloseForm()
    {
        if (_busy || (_subscriptionForm?.IsSaving ?? false))
        {
            return;
        }

        if (_subscriptionForm?.HasUnsavedChanges ?? false)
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
        _editingSubscription = null;
    }

    private void NoticeReceived(IntegrationsNotice notice)
    {
        _actionProblem = notice.Problem;
        _success = notice.Message;
    }

    private void SecretShownReceived(IntegrationSecretShown shown)
    {
        ShowSecret(shown.Name, shown.Secret, shown.Reason);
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
            _deliveriesReloadToken++;
        }
    }

    private void OpenDeliveriesAsync(WebhookSubscription subscription)
    {
        if (_busy || _formOpen)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _deliveriesId = subscription.Id;
        _deliveriesName = subscription.Name;
    }

    private void CloseDeliveries()
    {
        if (_busy)
        {
            return;
        }

        _deliveriesId = null;
        _deliveriesName = "";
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

    private static int ModuleRank(string module)
    {
        var index = Array.FindIndex(EventModuleOrder, candidate => string.Equals(candidate, module, StringComparison.OrdinalIgnoreCase));

        return index < 0 ? EventModuleOrder.Length : index;
    }
}
