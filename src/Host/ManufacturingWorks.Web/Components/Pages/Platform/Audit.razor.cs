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

    private static readonly IReadOnlyDictionary<string, string> ActionVerbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["accept"] = "Accepted",
        ["accepted"] = "Accepted",
        ["activate"] = "Activated",
        ["activated"] = "Activated",
        ["add"] = "Added",
        ["added"] = "Added",
        ["adjust"] = "Adjusted",
        ["adjusted"] = "Adjusted",
        ["allocate"] = "Allocated",
        ["allocated"] = "Allocated",
        ["amend"] = "Amended",
        ["amended"] = "Amended",
        ["apply"] = "Applied",
        ["applied"] = "Applied",
        ["approve"] = "Approved",
        ["approved"] = "Approved",
        ["assign"] = "Assigned",
        ["assigned"] = "Assigned",
        ["authorize"] = "Authorized",
        ["authorized"] = "Authorized",
        ["cancel"] = "Cancelled",
        ["cancelled"] = "Cancelled",
        ["canceled"] = "Cancelled",
        ["change"] = "Changed",
        ["changed"] = "Changed",
        ["clear"] = "Cleared",
        ["cleared"] = "Cleared",
        ["close"] = "Closed",
        ["closed"] = "Closed",
        ["complete"] = "Completed",
        ["completed"] = "Completed",
        ["confirm"] = "Confirmed",
        ["confirmed"] = "Confirmed",
        ["consume"] = "Consumed",
        ["consumed"] = "Consumed",
        ["count"] = "Counted",
        ["counted"] = "Counted",
        ["create"] = "Created",
        ["created"] = "Created",
        ["deactivate"] = "Deactivated",
        ["deactivated"] = "Deactivated",
        ["deliver"] = "Delivered",
        ["delivered"] = "Delivered",
        ["delete"] = "Deleted",
        ["deleted"] = "Deleted",
        ["dispatch"] = "Dispatched",
        ["dispatched"] = "Dispatched",
        ["export"] = "Exported",
        ["exported"] = "Exported",
        ["fail"] = "Failed",
        ["failed"] = "Failed",
        ["finish"] = "Finished",
        ["finished"] = "Finished",
        ["generate"] = "Generated",
        ["generated"] = "Generated",
        ["hold"] = "Held",
        ["held"] = "Held",
        ["import"] = "Imported",
        ["imported"] = "Imported",
        ["invite"] = "Invited",
        ["invited"] = "Invited",
        ["issue"] = "Issued",
        ["issued"] = "Issued",
        ["match"] = "Matched",
        ["matched"] = "Matched",
        ["open"] = "Opened",
        ["opened"] = "Opened",
        ["pass"] = "Passed",
        ["passed"] = "Passed",
        ["pay"] = "Paid",
        ["paid"] = "Paid",
        ["pending_approval"] = "Pending Approval",
        ["plan"] = "Planned",
        ["planned"] = "Planned",
        ["post"] = "Posted",
        ["posted"] = "Posted",
        ["provision"] = "Provisioned",
        ["provisioned"] = "Provisioned",
        ["reactivate"] = "Reactivated",
        ["reactivated"] = "Reactivated",
        ["receive"] = "Received",
        ["received"] = "Received",
        ["record"] = "Recorded",
        ["recorded"] = "Recorded",
        ["reject"] = "Rejected",
        ["rejected"] = "Rejected",
        ["release"] = "Released",
        ["released"] = "Released",
        ["reopen"] = "Reopened",
        ["reopened"] = "Reopened",
        ["report"] = "Reported",
        ["reported"] = "Reported",
        ["request"] = "Requested",
        ["requested"] = "Requested",
        ["reserve"] = "Reserved",
        ["reserved"] = "Reserved",
        ["return"] = "Returned",
        ["returned"] = "Returned",
        ["reverse"] = "Reversed",
        ["reversed"] = "Reversed",
        ["revoke"] = "Revoked",
        ["revoked"] = "Revoked",
        ["send"] = "Sent",
        ["sent"] = "Sent",
        ["start"] = "Started",
        ["started"] = "Started",
        ["submit"] = "Submitted",
        ["submitted"] = "Submitted",
        ["suspend"] = "Suspended",
        ["suspended"] = "Suspended",
        ["sync"] = "Synced",
        ["synced"] = "Synced",
        ["test"] = "Tested",
        ["tested"] = "Tested",
        ["transfer"] = "Transferred",
        ["transferred"] = "Transferred",
        ["update"] = "Updated",
        ["updated"] = "Updated",
        ["upsert"] = "Saved",
        ["upserted"] = "Saved",
        ["version"] = "Versioned",
        ["versioned"] = "Versioned",
        ["void"] = "Voided",
        ["voided"] = "Voided",
        ["waive"] = "Waived",
        ["waived"] = "Waived",
    };

    private static readonly HashSet<string> ModulePrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "accounting",
        "access",
        "control",
        "identity",
        "integrations",
        "inventory",
        "manufacturing",
        "masterdata",
        "platform",
        "procurement",
        "quality",
        "reporting",
        "sales",
        "webhooks",
    };

    private static readonly IReadOnlyDictionary<string, string> SubjectLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["approval"] = "Approval",
        ["bankstatement"] = "Bank statement",
        ["businesspartner"] = "Business partner",
        ["businesspartnercustomerprofile"] = "Customer profile",
        ["businesspartnersupplierprofile"] = "Supplier profile",
        ["businesspartnertaxregistration"] = "Tax registration",
        ["companysettings"] = "Company settings",
        ["customercreditnote"] = "Customer credit note",
        ["customerinvoice"] = "Customer invoice",
        ["customerprofile"] = "Customer profile",
        ["customerreceipt"] = "Customer receipt",
        ["disposition"] = "Disposition",
        ["inspection"] = "Inspection",
        ["invitation"] = "Invitation",
        ["item"] = "Item",
        ["itemcategory"] = "Item category",
        ["itemcompanysettings"] = "Item company settings",
        ["itemconversion"] = "Item conversion",
        ["journal"] = "Journal entry",
        ["material"] = "Material",
        ["membership"] = "Membership",
        ["paymentterms"] = "Payment terms",
        ["postingrule"] = "Posting rule",
        ["purchaserequisition"] = "Purchase requisition",
        ["purchasereturn"] = "Purchase return",
        ["quotation"] = "Quotation",
        ["rate"] = "Rate",
        ["result"] = "Result",
        ["revision"] = "Revision",
        ["rfq"] = "RFQ",
        ["roleassignment"] = "Role assignment",
        ["status"] = "Status",
        ["suppliercreditnote"] = "Supplier credit note",
        ["supplierdebitnote"] = "Supplier debit note",
        ["supplierinvoice"] = "Supplier invoice",
        ["supplierpayment"] = "Supplier payment",
        ["supplierprofile"] = "Supplier profile",
        ["taxcode"] = "Tax code",
        ["taxregistration"] = "Tax registration",
        ["uom"] = "Unit of measure",
    };

    private static readonly IReadOnlyDictionary<string, string> Acronyms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["api"] = "API",
        ["csv"] = "CSV",
        ["id"] = "ID",
        ["json"] = "JSON",
        ["npwp"] = "NPWP",
        ["po"] = "PO",
        ["rfq"] = "RFQ",
        ["sku"] = "SKU",
        ["so"] = "SO",
        ["uom"] = "UOM",
        ["url"] = "URL",
        ["utc"] = "UTC",
        ["vat"] = "VAT",
    };

    private static readonly IReadOnlyDictionary<string, string> EntityTypeLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Account"] = "Account",
        ["Attachment"] = "Attachment",
        ["BankStatement"] = "Bank statement",
        ["business_partner"] = "Business partner",
        ["CorrectiveAction"] = "Corrective action",
        ["CustomerCreditNote"] = "Customer credit note",
        ["CustomerInvoice"] = "Customer invoice",
        ["CustomerInvoiceRequest"] = "Customer invoice request",
        ["customer_profile"] = "Customer profile",
        ["CustomerReceipt"] = "Customer receipt",
        ["CycleCount"] = "Cycle count",
        ["DeliveryRequest"] = "Delivery request",
        ["Department"] = "Department",
        ["DocumentSeries"] = "Document series",
        ["document_series"] = "Document series",
        ["Facility"] = "Facility",
        ["FiscalPeriod"] = "Fiscal period",
        ["GoodsReceipt"] = "Goods receipt",
        ["Inspection"] = "Inspection",
        ["InspectionPlan"] = "Inspection plan",
        ["Invitation"] = "Invitation",
        ["item"] = "Item",
        ["item_category"] = "Item category",
        ["item_company_settings"] = "Item company settings",
        ["item_uom_conversion"] = "Item unit conversion",
        ["JournalEntry"] = "Journal entry",
        ["LegalEntity"] = "Legal entity",
        ["MaterialPlan"] = "Material plan",
        ["Membership"] = "Membership",
        ["Nonconformance"] = "Nonconformance",
        ["Organization"] = "Organization",
        ["partner_address"] = "Partner address",
        ["partner_contact"] = "Partner contact",
        ["payment_term"] = "Payment term",
        ["PostingRule"] = "Posting rule",
        ["ProductionDefinition"] = "Production definition",
        ["ProductionOrder"] = "Production order",
        ["PurchaseOrder"] = "Purchase order",
        ["PurchaseRequisition"] = "Purchase requisition",
        ["PurchaseReturn"] = "Purchase return",
        ["Quotation"] = "Quotation",
        ["Reservation"] = "Reservation",
        ["Rfq"] = "RFQ",
        ["SalesOrder"] = "Sales order",
        ["SalesReturn"] = "Sales return",
        ["StockAdjustment"] = "Stock adjustment",
        ["StockDisposition"] = "Stock disposition",
        ["StockPosting"] = "Stock posting",
        ["StockTransfer"] = "Stock transfer",
        ["StorageLocation"] = "Storage location",
        ["SupplierInvoice"] = "Supplier invoice",
        ["SupplierPayment"] = "Supplier payment",
        ["supplier_profile"] = "Supplier profile",
        ["TaxCode"] = "Tax code",
        ["tax_registration"] = "Tax registration",
        ["TaxReport"] = "Tax report",
        ["Tenant"] = "Tenant",
        ["uom"] = "Unit of measure",
        ["Warehouse"] = "Warehouse",
        ["WorkCenter"] = "Work center",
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

    private bool HasAppliedFilters =>
        _appliedEntityType.Length > 0
        || _appliedActorUserId is not null
        || _appliedEntityId is not null
        || _appliedCorrelationId.Length > 0
        || _appliedFrom is not null
        || _appliedTo is not null;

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

    private async Task ApplyFiltersAsync()
    {
        _filterProblem = null;

        if (!ValidateDraft(out var actorUserId, out var entityId, out var from, out var to, out var tenantId, out var problem))
        {
            _filterProblem = problem;
            return;
        }

        SetApplied(
            _entityType.Trim(),
            actorUserId,
            entityId,
            _correlationId.Trim(),
            from,
            to);
        _appliedTenantId = Session.IsPlatformOperator ? tenantId : null;
        ApplyTenantZone(_appliedTenantId ?? Session.TenantId);
        SyncDraftFromApplied();

        var query = FilterUrlQuery();
        _loadedKey = AppliedQueryKey();
        _selectedRecord = null;
        Nav.NavigateTo(query.Length == 0 ? "/audit" : $"/audit?{query}", replace: true);
        _problem = null;
        await _page.LoadAsync();
    }

    private async Task ClearFiltersAsync()
    {
        _filterProblem = null;
        SetApplied("", null, null, "", null, null);

        if (Session.IsPlatformOperator && _appliedTenantId is null && _tenants.Count > 0)
        {
            _appliedTenantId = _tenants[0].Id;
            _tenantId = _tenants[0].Id.ToString("D");
        }

        ApplyTenantZone(_appliedTenantId ?? Session.TenantId);
        SyncDraftFromApplied();
        var query = FilterUrlQuery();
        _loadedKey = AppliedQueryKey();
        _selectedRecord = null;
        Nav.NavigateTo(query.Length == 0 ? "/audit" : $"/audit?{query}", replace: true);
        _problem = null;
        await _page.LoadAsync();
    }

    private async Task PreviousPageAsync()
    {
        _selectedRecord = null;
        await _page.PreviousAsync();
    }

    private async Task NextPageAsync()
    {
        _selectedRecord = null;
        await _page.NextAsync();
    }

    private async Task PageSizeChangedAsync(int size)
    {
        _pageSize = size;
        _selectedRecord = null;
        await _page.LoadAsync();
    }

    private void OpenDetail(AuditRecord record)
    {
        _selectedRecord = record;
    }

    private void CloseDetail()
    {
        _selectedRecord = null;
    }

    private void SetToday()
    {
        var today = TodayInTenantZone();
        _from = FormatDate(today);
        _to = FormatDate(today);
    }

    private void SetLast7Days()
    {
        var today = TodayInTenantZone();
        _from = FormatDate(today.AddDays(-6));
        _to = FormatDate(today);
    }

    private void SetThisMonth()
    {
        var today = TodayInTenantZone();
        _from = FormatDate(new DateOnly(today.Year, today.Month, 1));
        _to = FormatDate(today);
    }

    private void ClearDates()
    {
        _from = "";
        _to = "";
    }

    private DateOnly TodayInTenantZone() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _zone).DateTime);

    private static string FormatDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private CursorPage<AuditRecord> CreatePage() =>
        new((cursor, cancellationToken) =>
            Api.GetAsync<Page<AuditRecord>>(BrowsePath(cursor), cancellationToken));

    private string BrowsePath(string? cursor)
    {
        var query = FilterQuery();
        query.Add($"limit={_pageSize}");

        if (!string.IsNullOrWhiteSpace(cursor))
        {
            query.Add($"cursor={Uri.EscapeDataString(cursor)}");
        }

        return $"audit-records?{string.Join('&', query)}";
    }

    private string ExportPath()
    {
        var query = FilterQuery();
        return query.Count == 0 ? "/downloads/audit" : $"/downloads/audit?{string.Join('&', query)}";
    }

    private List<string> FilterQuery()
    {
        var query = new List<string>();

        if (_appliedTenantId is { } tenantId)
        {
            query.Add($"tenantId={tenantId:D}");
        }

        if (_appliedEntityType.Length > 0)
        {
            query.Add($"entityType={Uri.EscapeDataString(_appliedEntityType)}");
        }

        if (_appliedActorUserId is { } actorUserId)
        {
            query.Add($"actorUserId={actorUserId:D}");
        }

        if (_appliedEntityId is { } entityId)
        {
            query.Add($"entityId={entityId:D}");
        }

        if (_appliedCorrelationId.Length > 0)
        {
            query.Add($"correlationId={Uri.EscapeDataString(_appliedCorrelationId)}");
        }

        if (_appliedFrom is { } from)
        {
            var start = StartOfDayUtc(from, _zone);
            query.Add($"from={Uri.EscapeDataString(start.ToString("O", CultureInfo.InvariantCulture))}");
        }

        if (_appliedTo is { } to)
        {
            var end = EndOfDayUtc(to, _zone);
            query.Add($"to={Uri.EscapeDataString(end.ToString("O", CultureInfo.InvariantCulture))}");
        }

        return query;
    }

    private string FilterUrlQuery()
    {
        var query = new List<string>();

        if (_appliedTenantId is { } tenantId)
        {
            query.Add($"tenantId={tenantId:D}");
        }

        if (_appliedEntityType.Length > 0)
        {
            query.Add($"entityType={Uri.EscapeDataString(_appliedEntityType)}");
        }

        if (_appliedActorUserId is { } actorUserId)
        {
            query.Add($"actorUserId={actorUserId:D}");
        }

        if (_appliedEntityId is { } entityId)
        {
            query.Add($"entityId={entityId:D}");
        }

        if (_appliedCorrelationId.Length > 0)
        {
            query.Add($"correlationId={Uri.EscapeDataString(_appliedCorrelationId)}");
        }

        if (_appliedFrom is { } from)
        {
            query.Add($"from={FormatDate(from)}");
        }

        if (_appliedTo is { } to)
        {
            query.Add($"to={FormatDate(to)}");
        }

        return string.Join('&', query);
    }

    private string CurrentParametersKey() => QueryKey(
        TenantIdQuery?.Trim(),
        EntityTypeQuery?.Trim(),
        ActorUserIdQuery?.Trim(),
        EntityIdQuery?.Trim(),
        CorrelationIdQuery?.Trim(),
        FromQuery?.Trim(),
        ToQuery?.Trim());

    private string AppliedQueryKey() => QueryKey(
        _appliedTenantId?.ToString("D") ?? "",
        _appliedEntityType,
        _appliedActorUserId?.ToString("D") ?? "",
        _appliedEntityId?.ToString("D") ?? "",
        _appliedCorrelationId,
        _appliedFrom is { } from ? FormatDate(from) : "",
        _appliedTo is { } to ? FormatDate(to) : "");

    private static string QueryKey(string? tenantId, string? entityType, string? actorUserId, string? entityId, string? correlationId, string? from, string? to) =>
        string.Join(QueryKeySeparator, new[]
        {
            tenantId ?? "",
            entityType ?? "",
            actorUserId ?? "",
            entityId ?? "",
            correlationId ?? "",
            from ?? "",
            to ?? "",
        });

    private bool TryReadQueryFilters(out ApiProblem? problem)
    {
        _entityType = EntityTypeQuery?.Trim() ?? "";
        _actorUserId = ActorUserIdQuery?.Trim() ?? "";
        _entityId = EntityIdQuery?.Trim() ?? "";
        _correlationId = CorrelationIdQuery?.Trim() ?? "";
        _from = FromQuery?.Trim() ?? "";
        _to = ToQuery?.Trim() ?? "";

        if (Session.IsPlatformOperator && !string.IsNullOrWhiteSpace(TenantIdQuery))
        {
            _tenantId = TenantIdQuery.Trim();
        }

        if (!ValidateDraft(out var actorUserId, out var entityId, out var from, out var to, out var tenantId, out problem))
        {
            _appliedTenantId = null;
            SetApplied("", null, null, "", null, null);
            return false;
        }

        _appliedTenantId = Session.IsPlatformOperator ? tenantId : null;
        if (Session.IsPlatformOperator && _appliedTenantId is { } selectedTenantId)
        {
            _tenantId = selectedTenantId.ToString("D");
        }

        ApplyTenantZone(_appliedTenantId ?? Session.TenantId);
        SetApplied(_entityType, actorUserId, entityId, _correlationId, from, to);
        SyncDraftFromApplied();
        problem = null;
        return true;
    }

    private bool ValidateDraft(
        out Guid? actorUserId,
        out Guid? entityId,
        out DateOnly? from,
        out DateOnly? to,
        out Guid? tenantId,
        out ApiProblem? problem)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        actorUserId = null;
        entityId = null;
        from = null;
        to = null;
        tenantId = null;

        if (Session.IsPlatformOperator)
        {
            var tenantRaw = _tenantId.Trim();

            if (tenantRaw.Length == 0)
            {
                fields[UiText.T("Tenant")] = UiText.T("Choose a tenant to view audit records.");
            }
            else if (!Guid.TryParse(tenantRaw, out var parsedTenant) || !_tenants.Any(candidate => candidate.Id == parsedTenant))
            {
                fields[UiText.T("Tenant")] = UiText.T("Choose a tenant from the list.");
            }
            else
            {
                tenantId = parsedTenant;
            }
        }

        var actorRaw = _actorUserId.Trim();

        if (actorRaw.Length > 0)
        {
            if (Guid.TryParse(actorRaw, out var parsedActor))
            {
                actorUserId = parsedActor;
            }
            else
            {
                fields[UiText.T("User ID")] = UiText.T("Enter a valid user identifier (GUID) or choose a user from the list.");
            }
        }

        var entityRaw = _entityId.Trim();

        if (entityRaw.Length > 0)
        {
            if (Guid.TryParse(entityRaw, out var parsedEntity))
            {
                entityId = parsedEntity;
            }
            else
            {
                fields[UiText.T("Record ID")] = UiText.T("Enter a valid record identifier (GUID).");
            }
        }

        var fromRaw = _from.Trim();

        if (fromRaw.Length > 0)
        {
            if (TryDate(fromRaw, out var parsedFrom))
            {
                from = parsedFrom;
            }
            else
            {
                fields[UiText.T("From")] = UiText.T("Enter a valid date in YYYY-MM-DD format.");
            }
        }

        var toRaw = _to.Trim();

        if (toRaw.Length > 0)
        {
            if (TryDate(toRaw, out var parsedTo))
            {
                to = parsedTo;
            }
            else
            {
                fields[UiText.T("To")] = UiText.T("Enter a valid date in YYYY-MM-DD format.");
            }
        }

        if (from is { } start && to is { } end && start > end)
        {
            fields[UiText.T("Date range")] = UiText.T("From must be on or before To.");
        }

        if (fields.Count == 0)
        {
            problem = null;
            return true;
        }

        problem = new ApiProblem("WEB_VALIDATION_FAILED", "", 0, fields);
        return false;
    }

    private void SetApplied(
        string entityType,
        Guid? actorUserId,
        Guid? entityId,
        string correlationId,
        DateOnly? from,
        DateOnly? to)
    {
        _appliedEntityType = entityType;
        _appliedActorUserId = actorUserId;
        _appliedEntityId = entityId;
        _appliedCorrelationId = correlationId;
        _appliedFrom = from;
        _appliedTo = to;
    }

    private void SyncDraftFromApplied()
    {
        _entityType = _appliedEntityType;
        _actorUserId = _appliedActorUserId?.ToString("D") ?? "";
        _entityId = _appliedEntityId?.ToString("D") ?? "";
        _correlationId = _appliedCorrelationId;
        _from = _appliedFrom is { } from ? FormatDate(from) : "";
        _to = _appliedTo is { } to ? FormatDate(to) : "";
    }

    private void ApplyTenantZone(Guid? tenantId)
    {
        var tenant = tenantId is { } id
            ? _tenants.FirstOrDefault(candidate => candidate.Id == id)
            : null;

        if (tenant is not null
            && !string.IsNullOrWhiteSpace(tenant.TimeZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(tenant.TimeZone, out var zone))
        {
            _timeZoneId = tenant.TimeZone;
            _zone = zone;
            return;
        }

        _timeZoneId = "UTC";
        _zone = TimeZoneInfo.Utc;
    }

    private static bool TryDate(string raw, out DateOnly value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        return DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    private static DateTimeOffset StartOfDayUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);

        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);

        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static DateTimeOffset EndOfDayUtc(DateOnly date, TimeZoneInfo zone) =>
        date == DateOnly.MaxValue
            ? DateTimeOffset.MaxValue
            : StartOfDayUtc(date.AddDays(1), zone).AddTicks(-1);

    private string LocalTimestamp(DateTimeOffset? value) =>
        value is null ? "—" : Display.TimestampInZoneWithOffset(value, _timeZoneId);

    private static string UtcTimestamp(DateTimeOffset? value) =>
        value is null ? "—" : Display.Timestamp(value);

    private static string ShortId(Guid? id) =>
        id is null ? "—" : id.Value.ToString("D")[..8];

    private static string ActorLabel(AuditRecord record) =>
        !string.IsNullOrWhiteSpace(record.Actor)
            ? record.Actor
            : !string.IsNullOrWhiteSpace(record.ActorEmail)
                ? record.ActorEmail
                : record.ActorUserId is null ? UiText.T("System") : ShortId(record.ActorUserId);

    private static string LegalEntityLabel(AuditRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.LegalEntityCode) && !string.IsNullOrWhiteSpace(record.LegalEntityName))
        {
            return $"{record.LegalEntityCode} · {record.LegalEntityName}";
        }

        if (!string.IsNullOrWhiteSpace(record.LegalEntityCode))
        {
            return record.LegalEntityCode;
        }

        if (!string.IsNullOrWhiteSpace(record.LegalEntityName))
        {
            return record.LegalEntityName;
        }

        return record.LegalEntityId is null ? UiText.T("Tenant-wide") : ShortId(record.LegalEntityId);
    }

    private static string ScopeLabel(AuditRecord record)
    {
        var scope = string.IsNullOrWhiteSpace(record.ScopeType) ? "—" : HumanizeIdentifier(record.ScopeType);
        return record.ScopeId is { } scopeId ? $"{scope} · {scopeId:D}" : scope;
    }

    private static string RecordTitle(AuditRecord record) =>
        $"{FriendlyEntityType(record.EntityType)} {ShortId(record.EntityId)}";

    private static string DetailAriaLabel(AuditRecord record) =>
        UiText.T("View details for {0} {1}", FriendlyAction(record.Action), FriendlyEntityType(record.EntityType));

    private static string DisplayOrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string ChangeSummary(AuditRecord record)
    {
        if (record.Before is null && record.After is null)
        {
            return "—";
        }

        var changes = BuildFieldChanges(record.Before, record.After);

        if (changes.Count == 0)
        {
            return UiText.T("No field changes");
        }

        var statusChange = changes.FirstOrDefault(change => change.Name.Equals("status", StringComparison.OrdinalIgnoreCase))
            ?? changes.FirstOrDefault(change => change.Name.EndsWith("status", StringComparison.OrdinalIgnoreCase));

        if (statusChange is not null
            && statusChange.Before != "—"
            && statusChange.After != "—"
            && statusChange.Before != statusChange.After)
        {
            return $"{statusChange.Label}: {statusChange.Before} → {statusChange.After}";
        }

        if (record.Before is null)
        {
            return changes.Count == 1 ? UiText.T("1 field set") : UiText.T("{0} fields set", changes.Count);
        }

        if (record.After is null)
        {
            return changes.Count == 1 ? UiText.T("1 field cleared") : UiText.T("{0} fields cleared", changes.Count);
        }

        return changes.Count == 1 ? UiText.T("1 field changed") : UiText.T("{0} fields changed", changes.Count);
    }

    private static List<FieldChange> BuildFieldChanges(JsonElement? before, JsonElement? after)
    {
        if (before is null && after is null)
        {
            return [];
        }

        var beforeValue = before.GetValueOrDefault();
        var afterValue = after.GetValueOrDefault();
        var beforeIsObject = before is not null && beforeValue.ValueKind == JsonValueKind.Object;
        var afterIsObject = after is not null && afterValue.ValueKind == JsonValueKind.Object;

        if ((before is not null && !beforeIsObject) || (after is not null && !afterIsObject))
        {
            if (before is not null && after is not null && JsonValuesEqual(beforeValue, afterValue))
            {
                return [];
            }

            var beforeText = before is null ? "—" : FormatJsonValue(beforeValue);
            var afterText = after is null ? "—" : FormatJsonValue(afterValue);

            return
            [
                new FieldChange(
                    "payload",
                    UiText.T("Payload"),
                    beforeText,
                    afterText,
                    before is not null && IsStructured(beforeValue),
                    after is not null && IsStructured(afterValue))
            ];
        }

        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (afterIsObject)
        {
            foreach (var property in afterValue.EnumerateObject())
            {
                if (seen.Add(property.Name))
                {
                    names.Add(property.Name);
                }
            }
        }

        if (beforeIsObject)
        {
            foreach (var property in beforeValue.EnumerateObject())
            {
                if (seen.Add(property.Name))
                {
                    names.Add(property.Name);
                }
            }
        }

        var changes = new List<FieldChange>();

        foreach (var name in names)
        {
            var hasBefore = false;
            var beforeProperty = default(JsonElement);

            if (beforeIsObject)
            {
                hasBefore = beforeValue.TryGetProperty(name, out beforeProperty);
            }

            var hasAfter = false;
            var afterProperty = default(JsonElement);

            if (afterIsObject)
            {
                hasAfter = afterValue.TryGetProperty(name, out afterProperty);
            }

            if (hasBefore && hasAfter && JsonValuesEqual(beforeProperty, afterProperty))
            {
                continue;
            }

            if (!hasBefore && !hasAfter)
            {
                continue;
            }

            changes.Add(new FieldChange(
                name,
                HumanizeField(name),
                hasBefore ? FormatFieldValue(name, beforeProperty) : "—",
                hasAfter ? FormatFieldValue(name, afterProperty) : "—",
                hasBefore && IsStructured(beforeProperty),
                hasAfter && IsStructured(afterProperty)));
        }

        return changes;
    }

    private static bool JsonValuesEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        return left.ValueKind switch
        {
            JsonValueKind.String => string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal),
            JsonValueKind.Number => string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal),
            JsonValueKind.Object or JsonValueKind.Array => string.Equals(CompactJson(left), CompactJson(right), StringComparison.Ordinal),
            _ => true,
        };
    }

    private static bool IsStructured(JsonElement value) =>
        value.ValueKind is JsonValueKind.Object or JsonValueKind.Array;

    private static string FormatFieldValue(string name, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String && name.EndsWith("status", StringComparison.OrdinalIgnoreCase))
        {
            var status = value.GetString();
            return string.IsNullOrWhiteSpace(status) ? "—" : Display.Label(status);
        }

        return FormatJsonValue(value);
    }

    private static string FormatJsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => string.IsNullOrEmpty(value.GetString()) ? "—" : value.GetString()!,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => UiText.T("Yes"),
        JsonValueKind.False => UiText.T("No"),
        JsonValueKind.Null or JsonValueKind.Undefined => "—",
        _ => CompactJson(value),
    };

    private static string CompactJson(JsonElement value) =>
        JsonSerializer.Serialize(value);

    private static string PrettyJson(JsonElement? value)
    {
        if (value is null)
        {
            return "—";
        }

        var node = JsonNode.Parse(value.Value.GetRawText());
        return node is null ? "—" : JsonSerializer.Serialize(node, PrettyJsonOptions);
    }

    private static string FriendlyAction(string? raw)
    {
        var code = raw?.Trim() ?? "";

        if (code.Length == 0)
        {
            return "—";
        }

        if (ActionVerbs.TryGetValue(code, out var directLabel))
        {
            return UiText.T(directLabel);
        }

        if (code.Contains('.'))
        {
            return HumanizeDottedAction(code) ?? HumanizeIdentifier(code);
        }

        if (code.Contains('-'))
        {
            var parts = SplitCode(code, '-');

            if (parts.Count > 1 && ActionVerbs.TryGetValue(parts[^1], out var verbLabel))
            {
                var subject = HumanizeSubject(parts.Take(parts.Count - 1));
                var verb = UiText.T(verbLabel).ToLowerInvariant();
                return Capitalize($"{subject} {verb}");
            }

            return HumanizeIdentifier(code);
        }

        if (code.Contains('_'))
        {
            var parts = SplitCode(code, '_');

            if (parts.Count > 1 && ActionVerbs.TryGetValue(parts[^1], out var verbLabel))
            {
                var subject = HumanizeSubject(parts.Take(parts.Count - 1));
                var verb = UiText.T(verbLabel).ToLowerInvariant();
                return Capitalize($"{subject} {verb}");
            }

            return HumanizeIdentifier(code);
        }

        return HumanizeIdentifier(code);
    }

    private static string? HumanizeDottedAction(string code)
    {
        var segments = SplitCode(code, '.');

        if (segments.Count < 2)
        {
            return null;
        }

        var list = new List<string>(segments);

        if (list.Count > 1 && ModulePrefixes.Contains(list[0]))
        {
            list.RemoveAt(0);
        }

        if (list.Count == 0)
        {
            return null;
        }

        var last = list[^1];
        var subjectParts = list.Take(list.Count - 1).ToList();
        var verbParts = SplitCode(last, '-', '_');

        if (verbParts.Count == 0)
        {
            return null;
        }

        if (verbParts.Count > 1)
        {
            subjectParts.AddRange(verbParts.Take(verbParts.Count - 1));
        }

        if (!ActionVerbs.TryGetValue(verbParts[^1], out var verbLabel))
        {
            return null;
        }

        var verb = UiText.T(verbLabel);
        var subject = HumanizeSubject(subjectParts);
        return subject.Length == 0 ? verb : Capitalize($"{subject} {verb.ToLowerInvariant()}");
    }

    private static string HumanizeSubject(IEnumerable<string> parts)
    {
        var tokens = parts
            .SelectMany(part => SplitCode(part, '-', '_'))
            .ToList();

        if (tokens.Count == 0)
        {
            return "";
        }

        if (SubjectLabels.TryGetValue(string.Concat(tokens), out var label))
        {
            return UiText.T(label);
        }

        return string.Join(' ', tokens.Select(token => UiText.Resolve(token) ?? token.ToLowerInvariant()));
    }

    private static List<string> SplitCode(string value, params char[] separators) =>
        value.Split(separators, StringSplitOptions.RemoveEmptyEntries).ToList();

    private static string FriendlyEntityType(string? raw)
    {
        var code = raw?.Trim() ?? "";

        if (code.Length == 0)
        {
            return "—";
        }

        return EntityTypeLabels.TryGetValue(code, out var label) ? UiText.T(label) : HumanizeIdentifier(code);
    }

    private static string HumanizeField(string name) => HumanizeIdentifier(name);

    private static string HumanizeIdentifier(string code)
    {
        var words = SplitWords(code);

        if (words.Count == 0)
        {
            return "—";
        }

        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];

            if (Acronyms.TryGetValue(word, out var acronym))
            {
                words[index] = acronym;
                continue;
            }

            var lower = word.ToLowerInvariant();
            words[index] = index == 0 ? Capitalize(lower) : lower;
        }

        return string.Join(' ', words);
    }

    private static List<string> SplitWords(string value)
    {
        var words = new List<string>();
        var current = new StringBuilder();

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];

            if (character is '_' or '-' or '.' or ' ')
            {
                FlushWord(words, current);
                continue;
            }

            if (current.Length > 0 && char.IsUpper(character))
            {
                var previous = value[index - 1];

                if (char.IsLower(previous) || char.IsDigit(previous))
                {
                    FlushWord(words, current);
                }
            }

            current.Append(character);
        }

        FlushWord(words, current);
        return words;
    }

    private static void FlushWord(List<string> words, StringBuilder current)
    {
        if (current.Length == 0)
        {
            return;
        }

        words.Add(current.ToString());
        current.Clear();
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
