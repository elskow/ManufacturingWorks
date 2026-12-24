using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Layout;

public partial class MainLayout
{
    [CascadingParameter] private Task<AuthenticationState>? AuthenticationState { get; set; }

    private bool _bootstrapped;
    private bool _switcherOpen;
    private bool _focusSwitcher;
    private bool _focusSearchTrigger;
    private string _appFilter = "";
    private readonly List<WorkspaceHit> _recent = [];
    private static readonly PaletteAction[] PaletteActions =
    [
        new("Open the flow board", "Move sales, purchasing, and production work forward", "/flow", Lucide.Kanban, null),
        new("New sales order", "Create a sales order with priced lines", "/sales/orders#create-sales-order", Lucide.Tag,
"sales.order.manage"),
        new("New purchase requisition", "Request materials or services", "/procurement/requisitions#create-requisition",
Lucide.Clipboard, "procurement.requisition.manage"),
        new("New goods receipt", "Receive a purchase order line", "/procurement/receipts#create-goods-receipt", Lucide.Inbox,
"procurement.receipt.post"),
        new("New production order", "Release production from a definition", "/manufacturing/orders#create-production-order",
Lucide.Factory, "manufacturing.order.manage"),
        new("New item", "Create an item and its tracking policy", "/items/new", Lucide.Package, "masterdata.item.manage"),
        new("New business partner", "Create a customer or supplier", "/partners/new", Lucide.Users,
"masterdata.partner.manage"),
        new("New journal entry", "Post a balanced manual entry", "/accounting/journals#create-manual-journal", Lucide.Book,
"accounting.journal.manage"),
    ];
    private string _theme = "light";
    private string _density = "comfortable";
    private DotNetObjectReference<MainLayout>? _self;
    private ElementReference _filterInput;
    private ErrorBoundary? _errorBoundary;

    private string ActiveUri => Nav.Uri;

    private bool IsTenantWorkspace => Session.TenantId is not null;

    private WorkspaceApp? CurrentApp
    {
        get
        {
            if (!Session.IsAuthenticated)
            {
                return null;
            }

            return AppCatalog.Match(new Uri(ActiveUri).AbsolutePath);
        }
    }

    private AppLink? CurrentLink
    {
        get
        {
            if (CurrentApp is null)
            {
                return null;
            }

            var uri = new Uri(ActiveUri);
            return AppCatalog.LinkFor(CurrentApp, uri.AbsolutePath, uri.Fragment.TrimStart('#'));
        }
    }

    private string? BreadcrumbLabel
    {
        get
        {
            if (CurrentApp is null || CurrentLink is null)
            {
                return null;
            }

            return string.Equals(CurrentLink.LabelKey, "Overview", StringComparison.Ordinal)
                && AppCatalog.PathOf(CurrentLink.Href) == AppCatalog.PathOf(CurrentApp.Href)
                ? null
                : CurrentLink.Label;
        }
    }

    private IReadOnlyList<WorkspaceApp> VisibleApps => AppCatalog.VisibleFor(Session);

    private IEnumerable<WorkspaceApp> FilteredApps =>
        VisibleApps.Where(app => _appFilter.Length == 0
            || app.Name.Contains(_appFilter, StringComparison.OrdinalIgnoreCase)
            || app.Description.Contains(_appFilter, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<WorkspaceHit> FilteredWorkspaceLinks
    {
        get
        {
            var query = _appFilter.Trim();

            if (query.Length == 0)
            {
                return [];
            }

            return VisibleApps
                .Where(app => app.Key != "home")
                .SelectMany(app => AppCatalog.SectionsFor(app, Session)
                    .SelectMany(section => section.Links
                        .Where(link => link.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || section.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || app.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        .Select(link => new WorkspaceHit(app.Name, section.Label, link))))
                .Take(12)
                .ToArray();
        }
    }

    private IEnumerable<PaletteAction> FilteredPaletteActions
    {
        get
        {
            var query = _appFilter.Trim();

            if (query.Length == 0 || !IsTenantWorkspace)
            {
                return [];
            }

            return PaletteActions
                .Where(action => (action.Permission is null || Session.HasPermission(action.Permission))
                    && (action.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || action.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .Take(6)
                .ToArray();
        }
    }

    private sealed record WorkspaceHit(string AppName, string Section, AppLink Link);

    private sealed record PaletteAction(string LabelKey, string DescriptionKey, string Href, SvgIcon Icon, string? Permission)
    {
        public string Label => UiText.T(LabelKey);
        public string Description => UiText.T(DescriptionKey);
    }

    private void RememberCurrentLink()
    {
        if (!Session.IsAuthenticated || CurrentApp is not { } app || CurrentLink is not { } link || link.Href == "/")
        {
            return;
        }

        var section = AppCatalog.SectionsFor(app, Session)
            .FirstOrDefault(candidate => candidate.Links.Any(item => item.Href == link.Href))
            ?.Label ?? "";

        _recent.RemoveAll(item => string.Equals(item.Link.Href, link.Href, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, new WorkspaceHit(app.Name, section, link));
        _ = JS.InvokeVoidAsync("mwShell.rememberVisit", link.Href);

        if (_recent.Count > 5)
        {
            _recent.RemoveRange(5, _recent.Count - 5);
        }
    }

    private void HydrateRecent(IEnumerable<string>? hrefs)
    {
        if (hrefs is null)
        {
            return;
        }

        foreach (var href in hrefs)
        {
            if (string.IsNullOrWhiteSpace(href) || _recent.Count >= 5)
            {
                continue;
            }

            var uri = new Uri(new Uri(Nav.BaseUri), href);
            var app = AppCatalog.Match(uri.AbsolutePath);

            if (app is null)
            {
                continue;
            }

            var link = AppCatalog.LinkFor(app, uri.AbsolutePath, uri.Fragment.TrimStart('#'));

            if (link is null || _recent.Any(item => string.Equals(item.Link.Href, link.Href, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var section = AppCatalog.SectionsFor(app, Session)
                .FirstOrDefault(candidate => candidate.Links.Any(item => item.Href == link.Href))
                ?.Label ?? "";

            _recent.Add(new WorkspaceHit(app.Name, section, link));
        }
    }

    protected override async Task OnInitializedAsync()
    {
        Session.Changed += HandleSessionChanged;
        Nav.LocationChanged += HandleLocationChanged;

        if (Session.IsAuthenticated)
        {
            RedirectPlatformIfNeeded();
            return;
        }

        if (_bootstrapped)
        {
            return;
        }

        _bootstrapped = true;

        var state = AuthenticationState is null ? null : await AuthenticationState;

        if (Session.IsAuthenticated)
        {
            RedirectPlatformIfNeeded();
            return;
        }

        if (Guid.TryParse(state?.User.FindFirst("sid")?.Value, out var sid) &&
            WebSessions.Find(sid) is { } webSession)
        {
            Session.Adopt(webSession, sid);
            RedirectPlatformIfNeeded();
            return;
        }

        Nav.NavigateTo("/sign-in", forceLoad: true);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            try
            {
                _theme = await JS.InvokeAsync<string>("mwTheme.get");
                _density = await JS.InvokeAsync<string>("mwDensity.get");
                _self = DotNetObjectReference.Create(this);
                await JS.InvokeVoidAsync("mwShell.watchHash", _self);
                await JS.InvokeVoidAsync("mwShell.watchShortcut", _self);
                var recentHrefs = await JS.InvokeAsync<string[]>("mwShell.recentVisits");
                HydrateRecent(recentHrefs);
                RememberCurrentLink();
                StateHasChanged();
            }
            catch (Exception exception) when (exception is ObjectDisposedException or JSDisconnectedException)
            {
                return;
            }
        }

        if (_focusSwitcher && _switcherOpen)
        {
            _focusSwitcher = false;
            await _filterInput.FocusAsync();
        }

        if (_focusSearchTrigger)
        {
            _focusSearchTrigger = false;
            await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync("mwShell.focusSearchTrigger").AsTask());
        }
    }

    private void RedirectPlatformIfNeeded()
    {
        if (Session.IsAuthenticated
            && Session.TenantId is null
            && !Nav.Uri.Contains("/platform", StringComparison.OrdinalIgnoreCase))
        {
            Nav.NavigateTo("/platform", forceLoad: true);
        }
    }

    private void HandleLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        RememberCurrentLink();

        if (Session.IsAuthenticated
            && Session.TenantId is null
            && !e.Location.Contains("/platform", StringComparison.OrdinalIgnoreCase))
        {
            Nav.NavigateTo("/platform", forceLoad: true);
        }

        _ = InvokeAsync(StateHasChanged);
    }

    private void HandleSessionChanged()
    {
        _ = InvokeAsync(() =>
        {
            if (!Session.IsAuthenticated)
            {
                Nav.NavigateTo("/sign-in", forceLoad: true);
            }

            StateHasChanged();
        });
    }

    private string Initials
    {
        get
        {
            var local = Session.Email?.Split('@')[0];

            return string.IsNullOrWhiteSpace(local)
                ? "U"
                : local[..Math.Min(2, local.Length)].ToUpperInvariant();
        }
    }

    [JSInvokable]
    public void HashChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    [JSInvokable]
    public void OpenSwitcherFromShortcut()
    {
        if (!IsTenantWorkspace)
        {
            return;
        }

        _switcherOpen = true;
        _appFilter = "";
        _focusSwitcher = true;
        _ = InvokeAsync(StateHasChanged);
    }

    private void OpenSwitcher()
    {
        _switcherOpen = true;
        _appFilter = "";
        _focusSwitcher = true;
    }

    private void CloseSwitcher()
    {
        _switcherOpen = false;
        _focusSearchTrigger = true;
    }

    private void HandleSwitcherKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape")
        {
            CloseSwitcher();
        }
    }

    private async Task ToggleTheme()
    {
        _theme = _theme == "dark" ? "light" : "dark";
        await JS.InvokeVoidAsync("mwTheme.set", _theme);
    }

    private async Task ToggleDensity()
    {
        _density = _density == "compact" ? "comfortable" : "compact";
        await JS.InvokeVoidAsync("mwDensity.set", _density);
    }

    private string CurrentCulture =>
        System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("id", StringComparison.OrdinalIgnoreCase)
            ? "id-ID"
            : "en-US";

    private void SwitchCulture()
    {
        var target = CurrentCulture == "id-ID" ? "en-US" : "id-ID";
        var returnUrl = new Uri(Nav.Uri).PathAndQuery;

        Nav.NavigateTo(
            $"/culture/set?culture={target}&returnUrl={Uri.EscapeDataString(returnUrl)}",
            forceLoad: true);
    }

    private async Task SubmitSignOutAsync()
    {
        await JS.InvokeVoidAsync("mwShell.submitSignOut");
    }

    private void RecoverFromError() => _errorBoundary?.Recover();

    private void ReloadPage() => Nav.NavigateTo(Nav.Uri, forceLoad: true);

    public void Dispose()
    {
        _self?.Dispose();
        Session.Changed -= HandleSessionChanged;
        Nav.LocationChanged -= HandleLocationChanged;
    }
}
