using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using ManufacturingWorks.Web.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Text.Json;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public enum DevTab
{
    Accounts,
    Workspace,
    Health,
}

public sealed record DevAccount(string Name, string Email, string Password, string Action);

public partial class DevDrawer : IDisposable
{
    private static readonly DevTab[] TabOrder = [DevTab.Accounts, DevTab.Workspace, DevTab.Health];

    [Inject] private IConfiguration Configuration { get; set; } = default!;

    [Inject] private IHostEnvironment Environment { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private DevProbe Probe { get; set; } = default!;

    private IReadOnlyList<DevAccount> _accounts = [];
    private List<LegalEntity> _entities = [];
    private ApiProblem? _workspaceProblem;
    private DevHealth? _health;
    private DevTab _tab = DevTab.Accounts;
    private bool _enabled;
    private bool _open;
    private bool _hydrated;
    private bool _busy;
    private bool _probeFailed;
    private DotNetObjectReference<DevDrawer>? _self;

    private static IReadOnlyList<DevTab> Tabs => TabOrder;

    private static IReadOnlyList<(string Label, string Href)> Links =>
    [
        (UiText.T("Flow board"), "/flow"),
        (UiText.T("Accounting"), "/accounting"),
        (UiText.T("Inspections"), "/quality/inspections"),
    ];

    private string Copied { get; set; } = "";

    private string PagePath
    {
        get
        {
            var path = new Uri(Nav.Uri).PathAndQuery;
            return path.Length == 0 ? "/" : path;
        }
    }

    private string HealthLabel => _health is null ? (_probeFailed ? UiText.T("unreachable") : UiText.T("probing…")) : $"{_health.Milliseconds} ms";

    private string HealthTitle => _health switch
    {
        null => UiText.T("Probing the API"),
        { Live: "ok", Ready: "ready" } => UiText.T("API ready"),
        { Live: "ok" } => UiText.T("API degraded"),
        _ => UiText.T("API unreachable"),
    };

    private string HealthDetail => _health switch
    {
        null => UiText.T("Waiting for the first probe."),
        { Live: "ok", Ready: "ready" } health => UiText.T("Live and ready in {0} ms.", health.Milliseconds),
        { Live: "ok" } health => UiText.T("Live, but the readiness probe answered “{0}”.", health.Ready),
        _ => UiText.T("The readiness endpoint did not answer. Check the API container."),
    };

    private string StatusTone => _health switch
    {
        null => _probeFailed ? "down" : "pending",
        { Live: "ok", Ready: "ready" } => "ok",
        { Live: "ok" } => "warn",
        _ => "down",
    };

    private string StatusDot => StatusTone switch
    {
        "ok" => "bg-success ring-2 ring-success/25",
        "warn" => "bg-warn ring-2 ring-warn/25",
        "down" => "bg-danger ring-2 ring-danger/25",
        _ => "bg-muted",
    };

    protected override void OnInitialized()
    {
        if (!Environment.IsDevelopment() || !Configuration.GetValue<bool>("Demo:ShowDevPanel"))
        {
            return;
        }

        var operatorEmail = Configuration["Demo:Email"];
        var operatorPassword = Configuration["Demo:Password"];

        if (string.IsNullOrWhiteSpace(operatorEmail) || string.IsNullOrWhiteSpace(operatorPassword))
        {
            return;
        }

        _enabled = true;

        var accounts = new List<DevAccount>
        {
            new(UiText.T("Demo operator"), operatorEmail, operatorPassword, UiText.T("Sign in as demo operator")),
        };

        var approverEmail = Configuration["Demo:ApproverEmail"];
        var approverPassword = Configuration["Demo:ApproverPassword"];

        if (!string.IsNullOrWhiteSpace(approverEmail) && !string.IsNullOrWhiteSpace(approverPassword))
        {
            accounts.Add(new DevAccount(UiText.T("Approver"), approverEmail, approverPassword, UiText.T("Sign in as approver")));
        }

        _accounts = accounts;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_enabled || _hydrated)
        {
            return;
        }

        bool open;
        DevTab tab;

        try
        {
            open = await JS.InvokeAsync<bool>("mwDev.isOpen");
            var storedTab = await JS.InvokeAsync<string>("mwDev.tab");
            tab = Enum.TryParse<DevTab>(storedTab, true, out var parsed) ? parsed : DevTab.Accounts;
        }
        catch (Exception exception) when (exception is JSDisconnectedException or ObjectDisposedException or InvalidOperationException)
        {
            return;
        }

        _hydrated = true;
        _open = open;
        _tab = tab;

        try
        {
            _self = DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("mwDev.watchToggle", _self);
        }
        catch (Exception exception) when (exception is JSDisconnectedException or ObjectDisposedException)
        {
            return;
        }

        StateHasChanged();

        if (_open)
        {
            await LoadAsync();
            StateHasChanged();
        }
    }

    private static string TabLabel(DevTab tab) => tab switch
    {
        DevTab.Accounts => UiText.T("Accounts"),
        DevTab.Workspace => UiText.T("Workspace"),
        _ => UiText.T("Health"),
    };

    private static string TabId(DevTab tab) => $"dev-tab-{tab.ToString().ToLowerInvariant()}";

    private static string PanelId(DevTab tab) => $"dev-panel-{tab.ToString().ToLowerInvariant()}";

    private async Task PersistAsync(string key, object value)
    {
        await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync(key, value).AsTask());
    }

    private async Task ToggleAsync()
    {
        _open = !_open;

        if (_open)
        {
            await LoadAsync();
        }
        else
        {
            await PersistAsync("mwDev.setOpen", false);
        }
    }

    private async Task CloseAsync()
    {
        _open = false;
        await PersistAsync("mwDev.setOpen", false);
    }

    private async Task SelectTabAsync(DevTab tab)
    {
        if (_tab == tab)
        {
            return;
        }

        _tab = tab;
        await PersistAsync("mwDev.setTab", tab.ToString().ToLowerInvariant());
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        await PersistAsync("mwDev.setOpen", _open);

        if (_tab == DevTab.Workspace)
        {
            await LoadWorkspaceAsync();
        }

        await RefreshAsync();
    }

    private async Task LoadWorkspaceAsync()
    {
        if (!Session.IsAuthenticated || _entities.Count > 0)
        {
            return;
        }

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _workspaceProblem = entities.Problem;
            return;
        }

        _workspaceProblem = null;
        _entities = entities.Value;
    }

    private async Task RefreshAsync()
    {
        _busy = true;

        try
        {
            _health = await Probe.ReadAsync();
            _probeFailed = false;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            _health = null;
            _probeFailed = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task CopyTenantAsync()
    {
        if (Session.TenantId is { } tenantId)
        {
            await CopyAsync(tenantId.ToString(), "tenant");
        }
    }

    private Task CopyEntityAsync(LegalEntity entity) => CopyAsync(entity.Id.ToString(), entity.Code);

    private async Task CopyAsync(string value, string label)
    {
        try
        {
            if (await JS.InvokeAsync<bool>("mwDev.copy", value))
            {
                Copied = label;
                StateHasChanged();
                _ = ClearCopiedAsync(label);
            }
        }
        catch (Exception exception) when (exception is JSDisconnectedException or ObjectDisposedException)
        {
            return;
        }
    }

    private async Task ClearCopiedAsync(string label)
    {
        await Task.Delay(1600);

        if (Copied != label)
        {
            return;
        }

        Copied = "";
        await InvokeAsync(StateHasChanged);
    }

    [JSInvokable]
    public void CloseFromShortcut()
    {
        if (!_open)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            await CloseAsync();
            StateHasChanged();
        });
    }

    [JSInvokable]
    public void ToggleFromShortcut()
    {
        _ = InvokeAsync(async () =>
        {
            await ToggleAsync();
            StateHasChanged();
        });
    }

    private void HandleKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape" && _open)
        {
            _ = InvokeAsync(async () =>
            {
                await CloseAsync();
                StateHasChanged();
            });
        }
    }

    private void HandleTabKeyDown(KeyboardEventArgs args)
    {
        var index = Array.IndexOf(TabOrder, _tab);
        var next = args.Key switch
        {
            "ArrowRight" => (index + 1) % TabOrder.Length,
            "ArrowLeft" => (index - 1 + TabOrder.Length) % TabOrder.Length,
            "Home" => 0,
            "End" => TabOrder.Length - 1,
            _ => -1,
        };

        if (next < 0)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            await SelectTabAsync(TabOrder[next]);
            StateHasChanged();
        });
    }

    public void Dispose() => _self?.Dispose();
}
