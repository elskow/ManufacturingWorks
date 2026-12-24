using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.Payments;

public partial class PaymentInstructionsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    private List<PaymentInstruction> _instructions = [];
    private List<CustomerInvoice> _invoices = [];
    private List<CustomerInvoice> _openInvoices = [];
    private List<BusinessPartner> _partners = [];
    private List<Account> _accounts = [];
    private List<Account> _bankAccounts = [];
    private PaymentProviderCatalog? _catalog;
    private List<PaymentProviderSetting> _settings = [];

    private ApiProblem? _pageProblem;
    private ApiProblem? _createProblem;
    private ApiProblem? _settingsProblem;
    private string? _success;
    private bool _loading;
    private bool _createBusy;
    private bool _settingsBusy;

    private Guid? _invoiceId;
    private string? _instructionProvider;
    private string _method = "qris";
    private string _bankCode = "";
    private string _bankAccountCode = "";
    private string? _createKey;

    private string _settingProvider = "";
    private string _settingEnvironment = "sandbox";
    private readonly Dictionary<string, string> _credentialValues = new(StringComparer.Ordinal);
    private bool _isActive = true;

    private Guid? _loadedEntityId;

    private IReadOnlyList<PaymentProviderItem> Providers => _catalog?.Providers ?? [];
    private PaymentProviderItem? SelectedProvider => Providers.FirstOrDefault(x => x.Code == _instructionProvider);
    private PaymentProviderMethod? SelectedMethod => SelectedProvider?.Methods.FirstOrDefault(x => x.Code == _method);
    private IReadOnlyList<PaymentProviderMethod> SelectedMethods => SelectedProvider?.Methods ?? [];
    private IReadOnlyList<PaymentProviderBank> SelectedBanks => SelectedMethod?.Banks ?? [];
    private PaymentProviderItem? SettingProvider => Providers.FirstOrDefault(x => x.Code == _settingProvider);
    private PaymentProviderSetting? CurrentSetting => _settings.FirstOrDefault(x => x.Provider == _settingProvider && x.Environment == _settingEnvironment);
    private bool HasActiveProvider => _catalog is not null
        && _settings.Any(x => x.Provider == _instructionProvider
            && x.Environment == _catalog.InstructionEnvironment
            && x.IsActive);

    private bool _canCreate => Session.HasPermission("accounting.subledger.manage");
    private bool _canManageSettings => Session.HasPermission("accounting.account.manage");

    protected override async Task OnParametersSetAsync()
    {
        if (!Active || EntityId is not { } entityId || entityId == Guid.Empty || _loadedEntityId == entityId)
        {
            return;
        }

        _loadedEntityId = entityId;
        await LoadAsync(entityId);
    }

    private void InstructionFieldsChanged() => _createKey = null;

    private void InstructionProviderChanged()
    {
        _createKey = null;
        var provider = SelectedProvider;

        if (provider is null)
        {
            _method = "";
            _bankCode = "";
            return;
        }

        if (provider.Methods.All(x => x.Code != _method))
        {
            _method = provider.Methods.FirstOrDefault()?.Code ?? "";
        }

        if (_method != "va" || SelectedBanks.All(x => x.Code != _bankCode))
        {
            _bankCode = "";
        }
    }

    private void InstructionMethodChanged()
    {
        _createKey = null;

        if (_method != "va" || SelectedBanks.All(x => x.Code != _bankCode))
        {
            _bankCode = "";
        }
    }

    private void SettingSelectionChanged()
    {
        _credentialValues.Clear();
        _settingsProblem = null;
        _isActive = CurrentSetting?.IsActive ?? true;
    }

    private void SetCredentialValue(string key, string? value) =>
        _credentialValues[key] = value ?? "";

    private string CredentialValue(string key) =>
        _credentialValues.TryGetValue(key, out var value) ? value : "";

    private string CredentialPlaceholder(PaymentProviderCredentialField field) =>
        CurrentSetting is { } existing
        && existing.ConfiguredFields.Contains(field.Key, StringComparer.Ordinal)
            ? UiText.T("Leave blank to keep the stored value")
            : field.Label;

    private async Task ReloadAsync()
    {
        if (EntityId is { } entityId)
        {
            await LoadAsync(entityId);
        }
    }

    private async Task LoadAsync(Guid entityId)
    {
        _loading = true;
        _pageProblem = null;
        try
        {
            var instructionsTask = Api.GetAllAsync<PaymentInstruction>($"payment-instructions?legalEntityId={entityId}");
            var invoicesTask = Api.GetAllAsync<CustomerInvoice>($"customer-invoices?legalEntityId={entityId}");
            var partnersTask = Api.GetAllAsync<BusinessPartner>("partners");
            var accountsTask = Api.GetAllAsync<Account>($"accounts?legalEntityId={entityId}");
            var catalogTask = Api.GetAsync<PaymentProviderCatalog>("payment-providers");
            var settingsTask = Api.GetAsync<List<PaymentProviderSetting>>($"payment-provider-settings?legalEntityId={entityId}");
            await Task.WhenAll(instructionsTask, invoicesTask, partnersTask, accountsTask, catalogTask, settingsTask);

            if (!instructionsTask.Result.Ok || instructionsTask.Result.Value is null)
            {
                _pageProblem = instructionsTask.Result.Problem;
                return;
            }

            if (!catalogTask.Result.Ok || catalogTask.Result.Value is null)
            {
                _pageProblem = catalogTask.Result.Problem;
                return;
            }

            if (!settingsTask.Result.Ok || settingsTask.Result.Value is null)
            {
                _pageProblem = settingsTask.Result.Problem;
                return;
            }

            var firstCatalogLoad = _catalog is null;
            _catalog = catalogTask.Result.Value;
            _settings = settingsTask.Result.Value;
            _instructions = instructionsTask.Result.Value;
            _invoices = invoicesTask.Result.Ok ? invoicesTask.Result.Value ?? [] : [];
            _partners = partnersTask.Result.Ok ? partnersTask.Result.Value ?? [] : [];
            _accounts = accountsTask.Result.Ok ? accountsTask.Result.Value ?? [] : [];
            _openInvoices = _invoices
                .Where(x => x.Status is "posted" or "partially_paid"
                    && x.Currency == "IDR"
                    && x.OutstandingAmount.AmountValue > 0
                    && decimal.Truncate(x.OutstandingAmount.AmountValue) == x.OutstandingAmount.AmountValue)
                .OrderBy(x => x.DueDate)
                .ThenBy(x => x.DocumentNumber, StringComparer.Ordinal)
                .ToList();
            _bankAccounts = _accounts
                .Where(x => x.Active && string.Equals(x.ControlRole, "bank", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ToList();

            if (firstCatalogLoad)
            {
                _settingEnvironment = _catalog.InstructionEnvironment;
                _settingProvider = Providers.FirstOrDefault()?.Code ?? "";
                _isActive = CurrentSetting?.IsActive ?? true;
            }
            else if (SettingProvider is null)
            {
                _settingProvider = Providers.FirstOrDefault()?.Code ?? "";
                SettingSelectionChanged();
            }

            if (SelectedProvider is null)
            {
                var active = Providers.FirstOrDefault(provider =>
                    _settings.Any(setting => setting.Provider == provider.Code
                        && setting.Environment == _catalog.InstructionEnvironment
                        && setting.IsActive));
                _instructionProvider = (active ?? Providers.FirstOrDefault())?.Code;
                _method = SelectedProvider?.Methods.FirstOrDefault()?.Code ?? "";
                _bankCode = "";
            }
            else if (SelectedMethod is null)
            {
                _method = SelectedProvider.Methods.FirstOrDefault()?.Code ?? "";
                _bankCode = "";
            }

            if (_method != "va" || SelectedBanks.All(x => x.Code != _bankCode))
            {
                _bankCode = "";
            }

            if (_invoiceId is { } selected && _openInvoices.All(x => x.Id != selected))
            {
                _invoiceId = null;
            }

            if (_bankAccounts.All(x => x.Code != _bankAccountCode))
            {
                _bankAccountCode = _bankAccounts.FirstOrDefault()?.Code ?? "";
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task SaveSettingsAsync()
    {
        if (EntityId is not { } entityId || SettingProvider is null)
        {
            return;
        }

        _settingsProblem = null;
        _success = null;
        _settingsBusy = true;
        try
        {
            var existing = CurrentSetting;
            var credentials = _credentialValues
                .Where(x => !string.IsNullOrWhiteSpace(x.Value))
                .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            var result = await Api.PutAsync<PaymentProviderSetting>(
                "payment-provider-settings",
                new
                {
                    legalEntityId = entityId,
                    provider = _settingProvider,
                    environment = _settingEnvironment,
                    credentials,
                    isActive = _isActive,
                },
                ifMatch: existing?.Version);
            if (!result.Ok)
            {
                _settingsProblem = result.Problem;
                return;
            }

            _credentialValues.Clear();
            _success = UiText.T("{0} {1} settings saved.", ProviderName(_settingProvider), AccountingInputs.EnvironmentLabel(_settingEnvironment));
            await LoadAsync(entityId);
        }
        finally
        {
            _settingsBusy = false;
        }
    }

    private async Task CreateInstructionAsync()
    {
        if (EntityId is not { } entityId
            || _invoiceId is not { } invoiceId
            || string.IsNullOrWhiteSpace(_instructionProvider)
            || SelectedMethod is null
            || !HasActiveProvider
            || string.IsNullOrWhiteSpace(_bankAccountCode)
            || (_method == "va" && string.IsNullOrWhiteSpace(_bankCode)))
        {
            return;
        }

        _createProblem = null;
        _success = null;
        _createBusy = true;
        try
        {
            _createKey ??= AccountingInputs.NewKey("payment-instruction");
            var result = await Api.PostAsync<PaymentInstruction>(
                $"customer-invoices/{invoiceId}/payment-instructions",
                new
                {
                    provider = _instructionProvider,
                    method = _method,
                    bankCode = _method == "va" ? _bankCode : null,
                    bankAccountCode = _bankAccountCode,
                },
                idempotencyKey: _createKey);
            if (!result.Ok)
            {
                _createProblem = result.Problem;
                return;
            }

            _createKey = null;
            _success = result.Value is { } created
                ? !string.IsNullOrWhiteSpace(created.VirtualAccountNumber)
                    ? UiText.T("Created {0} via {1} ({2}). Share virtual account {3} with the customer.", created.DocumentNumber, ProviderName(created.Provider), MethodLabel(created), created.VirtualAccountNumber)
                    : UiText.T("Created {0} via {1} ({2}). Open the payment page to share or pay it.", created.DocumentNumber, ProviderName(created.Provider), MethodLabel(created))
                : UiText.T("Payment instruction created.");
            _invoiceId = null;
            await LoadAsync(entityId);
        }
        finally
        {
            _createBusy = false;
        }
    }

    private async Task CopyAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            if (await JS.InvokeAsync<bool>("mwShell.copyText", text))
            {
                _success = UiText.T("Virtual account number copied.");
            }
        }
        catch (JSException)
        {
        }
    }

    private string ConfiguredFieldLabels(PaymentProviderSetting setting, PaymentProviderItem provider)
    {
        var labels = provider.CredentialFields
            .Where(field => setting.ConfiguredFields.Contains(field.Key, StringComparer.Ordinal))
            .Select(field => field.Label)
            .ToList();
        return labels.Count == 0 ? UiText.T("no readable fields") : string.Join(", ", labels);
    }

    private string ProviderName(string code) =>
        Providers.FirstOrDefault(x => x.Code == code)?.Name ?? Display.Label(code);

    private string PartnerLabel(Guid customerId)
    {
        var partner = _partners.FirstOrDefault(x => x.Id == customerId);
        return partner is null ? customerId.ToString("N")[..8] : $"{partner.Code} · {partner.Name}";
    }

    private string InvoiceLabel(Guid invoiceId)
    {
        var invoice = _invoices.FirstOrDefault(x => x.Id == invoiceId);
        return invoice is null ? invoiceId.ToString("N")[..8] : $"{invoice.DocumentNumber} · {PartnerLabel(invoice.CustomerId)}";
    }

    private string MethodLabel(PaymentInstruction instruction)
    {
        if (instruction.Method == "qris")
        {
            return "QRIS";
        }

        if (instruction.Method == "va")
        {
            var bank = Providers
                .FirstOrDefault(x => x.Code == instruction.Provider)?
                .Methods.FirstOrDefault(x => x.Code == "va")?
                .Banks.FirstOrDefault(x => x.Code == instruction.BankCode);
            return UiText.T("Virtual account · {0}", bank?.Label ?? instruction.BankCode?.ToUpperInvariant() ?? "");
        }

        return Display.Label(instruction.Method);
    }
}
