using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Audit
{
    private const char QueryKeySeparator = '\u001F';

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly IReadOnlyList<EntityTypeOption> KnownEntityTypes =
        EntityTypeLabels
            .Select(pair => new EntityTypeOption(pair.Key, pair.Value))
            .OrderBy(option => option.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(option => option.Value, StringComparer.Ordinal)
            .ToArray();

    [SupplyParameterFromQuery] public string? Error { get; set; }

    [SupplyParameterFromQuery] public string? Detail { get; set; }

    [SupplyParameterFromQuery(Name = "entityType")] public string? EntityTypeQuery { get; set; }

    [SupplyParameterFromQuery(Name = "actorUserId")] public string? ActorUserIdQuery { get; set; }

    [SupplyParameterFromQuery(Name = "entityId")] public string? EntityIdQuery { get; set; }

    [SupplyParameterFromQuery(Name = "correlationId")] public string? CorrelationIdQuery { get; set; }

    [SupplyParameterFromQuery(Name = "from")] public string? FromQuery { get; set; }

    [SupplyParameterFromQuery(Name = "to")] public string? ToQuery { get; set; }

    [SupplyParameterFromQuery(Name = "tenantId")] public string? TenantIdQuery { get; set; }

    [Inject] private NavigationManager Nav { get; set; } = default!;

    private CursorPage<AuditRecord> _page = null!;
    private int _pageSize = 50;
    private ApiProblem? _problem;
    private ApiProblem? _filterProblem;
    private List<Tenant> _tenants = [];
    private List<Membership> _memberships = [];
    private string _timeZoneId = "UTC";
    private TimeZoneInfo _zone = TimeZoneInfo.Utc;
    private AuditRecord? _selectedRecord;
    private bool _initialized;
    private string _loadedKey = "";

    private string _tenantId = "";
    private string _entityType = "";
    private string _actorUserId = "";
    private string _entityId = "";
    private string _correlationId = "";
    private string _from = "";
    private string _to = "";

    private Guid? _appliedTenantId;
    private string _appliedEntityType = "";
    private Guid? _appliedActorUserId;
    private Guid? _appliedEntityId;
    private string _appliedCorrelationId = "";
    private DateOnly? _appliedFrom;
    private DateOnly? _appliedTo;

    private sealed record EntityTypeOption(string Value, string Label);

    private sealed record UserOption(string Value, string Label);

    private sealed record FieldChange(
        string Name,
        string Label,
        string Before,
        string After,
        bool BeforeStructured,
        bool AfterStructured);

    private string TimeZoneLabel
    {
        get
        {
            if (string.Equals(_timeZoneId, "UTC", StringComparison.OrdinalIgnoreCase))
            {
                return "UTC";
            }

            var offset = _zone.GetUtcOffset(DateTimeOffset.UtcNow);
            var sign = offset < TimeSpan.Zero ? "-" : "+";
            var absolute = offset.Duration();
            var hours = (int)absolute.TotalHours;
            var minutes = absolute.Minutes;

            return minutes == 0
                ? $"{_timeZoneId} · UTC{sign}{hours}"
                : $"{_timeZoneId} · UTC{sign}{hours}:{minutes:00}";
        }
    }

    private UserOption? UnlistedUserOption
    {
        get
        {
            var candidate = _actorUserId.Trim();

            if (candidate.Length == 0 && _appliedActorUserId is { } applied)
            {
                candidate = applied.ToString("D");
            }

            if (candidate.Length == 0)
            {
                return null;
            }

            if (_memberships.Any(membership =>
                    string.Equals(membership.UserId.ToString("D"), candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            var label = Guid.TryParse(candidate, out var id)
                ? UiText.T("Unlisted user · {0}", ShortId(id))
                : candidate;

            return new UserOption(candidate, label);
        }
    }

    private string? UnknownEntityType
    {
        get
        {
            var candidate = _entityType.Trim();

            if (candidate.Length == 0)
            {
                candidate = _appliedEntityType;
            }

            if (candidate.Length == 0)
            {
                return null;
            }

            return EntityTypeLabels.ContainsKey(candidate) ? null : candidate;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        _page = CreatePage();

        if (!string.IsNullOrWhiteSpace(Error))
        {
            _problem = new ApiProblem(
                Error,
                string.IsNullOrWhiteSpace(Detail) ? UiText.T("The export did not complete.") : Detail,
                0,
                new Dictionary<string, string>());
        }

        if (!Session.IsAuthenticated)
        {
            _initialized = true;
            return;
        }

        await LoadReferenceAsync();
        _initialized = true;
        _loadedKey = CurrentParametersKey();

        if (TryReadQueryFilters(out var problem))
        {
            _filterProblem = null;
            await _page.LoadAsync();
            return;
        }

        _filterProblem = problem;
        _page = CreatePage();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (!_initialized || !Session.IsAuthenticated)
        {
            return;
        }

        var key = CurrentParametersKey();

        if (key == _loadedKey)
        {
            return;
        }

        _loadedKey = key;
        _selectedRecord = null;

        if (TryReadQueryFilters(out var problem))
        {
            _filterProblem = null;
            _problem = null;
            await _page.LoadAsync();
            return;
        }

        _filterProblem = problem;
        _problem = null;
        _page = CreatePage();
    }

    private async Task LoadReferenceAsync()
    {
        var tenantsTask = Api.GetAllAsync<Tenant>("tenants");
        var membershipsTask = Api.GetAllAsync<Membership>("memberships");
        await Task.WhenAll(tenantsTask, membershipsTask);

        var tenants = await tenantsTask;

        if (tenants.Ok && tenants.Value is not null)
        {
            _tenants = tenants.Value;
            _timeZoneId = "UTC";
            _zone = TimeZoneInfo.Utc;

            if (Session.IsPlatformOperator)
            {
                if (string.IsNullOrWhiteSpace(_tenantId) && _tenants.Count > 0)
                {
                    _tenantId = _tenants[0].Id.ToString("D");
                }

                if (Guid.TryParse(_tenantId, out var selectedTenantId))
                {
                    ApplyTenantZone(selectedTenantId);
                }
            }
            else
            {
                ApplyTenantZone(Session.TenantId);
            }
        }

        var memberships = await membershipsTask;

        if (memberships.Ok && memberships.Value is not null)
        {
            _memberships = memberships.Value
                .GroupBy(membership => membership.UserId)
                .Select(group => group.First())
                .OrderBy(membership => membership.Email, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

}
