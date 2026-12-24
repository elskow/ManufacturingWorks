using System.Globalization;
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
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData.Panels.Partners.Detail;

public partial class ProfilesTabPanel
{
    [Parameter] public BusinessPartner? Selected { get; set; }

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public IReadOnlyList<PaymentTerms> Terms { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxRegistration> Taxes { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public CustomerProfile? CustomerProfile { get; set; }

    [Parameter] public SupplierProfile? SupplierProfile { get; set; }

    [Parameter] public IReadOnlyList<PriceList> CustomerPriceLists { get; set; } = [];

    [Parameter] public Guid? CustomerEntityId { get; set; }

    [Parameter] public Guid? SupplierEntityId { get; set; }

    [Parameter] public int CustomerLoadToken { get; set; }

    [Parameter] public int SupplierLoadToken { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback<Guid?> CustomerEntityChanged { get; set; }

    [Parameter] public EventCallback<Guid?> SupplierEntityChanged { get; set; }

    [Parameter] public EventCallback<CustomerProfile> CustomerProfileSaved { get; set; }

    [Parameter] public EventCallback<SupplierProfile> SupplierProfileSaved { get; set; }

    private bool _busy;
    private CustomerProfile? _customerProfile;
    private SupplierProfile? _supplierProfile;
    private IReadOnlyList<TaxRegistration> _taxes = [];
    private int _seededCustomerToken = -1;
    private int _seededSupplierToken = -1;
    private List<PriceList> _customerPriceLists = [];
    private Guid? _customerEntityId;
    private string _customerCreditLimit = "";
    private string _customerTermCode = "";
    private string _customerTaxCode = "";
    private string _customerSalesCurrency = "";
    private Guid? _customerPriceListId;
    private string _customerCreditLimitReference = "";
    private bool _customerActive = true;

    private Guid? _supplierEntityId;
    private string _supplierTermCode = "";
    private string _supplierPurchasingCurrency = "";
    private Guid? _supplierTaxRegistrationId;
    private bool _supplierActive = true;

    private async Task SetActionProblemAsync(ApiProblem? problem) =>
        await ActionProblemChanged.InvokeAsync(problem);

    private async Task SetSuccessAsync(string? success) =>
        await SuccessChanged.InvokeAsync(success);

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    protected override void OnParametersSet()
    {
        _taxes = Taxes;

        if (CustomerLoadToken != _seededCustomerToken)
        {
            _seededCustomerToken = CustomerLoadToken;
            _customerProfile = CustomerProfile;
            _customerPriceLists = CustomerPriceLists.ToList();
            _customerEntityId = CustomerEntityId;

            if (_customerProfile is { } customer)
            {
                _customerCreditLimit = customer.CreditLimit?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "";
                _customerTermCode = customer.PaymentTermCode ?? "";
                _customerTaxCode = customer.TaxCode ?? "";
                _customerSalesCurrency = customer.SalesCurrencyCode ?? "";
                _customerPriceListId = customer.PriceListId;
                _customerCreditLimitReference = customer.CreditLimitReference ?? "";
                _customerActive = customer.IsActive;
            }
            else
            {
                ResetCustomerForm();
            }
        }

        if (SupplierLoadToken != _seededSupplierToken)
        {
            _seededSupplierToken = SupplierLoadToken;
            _supplierProfile = SupplierProfile;
            _supplierEntityId = SupplierEntityId;

            if (_supplierProfile is { } supplier)
            {
                _supplierTermCode = supplier.PaymentTermCode ?? "";
                _supplierPurchasingCurrency = supplier.PurchasingCurrencyCode ?? "";
                _supplierTaxRegistrationId = supplier.TaxRegistrationId;
                _supplierActive = supplier.IsActive;
            }
            else
            {
                ResetSupplierForm();
            }
        }
    }

    private async Task CustomerEntityChangedAsync() =>
        await CustomerEntityChanged.InvokeAsync(_customerEntityId);

    private async Task SupplierEntityChangedAsync() =>
        await SupplierEntityChanged.InvokeAsync(_supplierEntityId);
    private IEnumerable<TaxRegistration> SelectableTaxRegistrations =>
        _taxes.Where(x => x.IsActive || x.Id == _supplierTaxRegistrationId);
    private void ResetCustomerForm()
    {
        _customerCreditLimit = "";
        _customerTermCode = "";
        _customerTaxCode = "";
        _customerSalesCurrency = "";
        _customerPriceListId = null;
        _customerCreditLimitReference = "";
        _customerActive = true;
    }
    private void ResetSupplierForm()
    {
        _supplierTermCode = "";
        _supplierPurchasingCurrency = "";
        _supplierTaxRegistrationId = null;
        _supplierActive = true;
    }
    private async Task SaveCustomerProfileAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        if (_customerEntityId is not { } entityId)
        {
            await SetActionProblemAsync(Missing("legalEntityId", UiText.T("Choose a legal entity.")));
            return;
        }

        decimal? creditLimit = null;

        if (!string.IsNullOrWhiteSpace(_customerCreditLimit))
        {
            if (!TryMoney(_customerCreditLimit, out var parsed))
            {
                await SetActionProblemAsync(Missing("creditLimit", UiText.T("Enter a credit limit of zero or more.")));
                return;
            }

            creditLimit = parsed;
        }

        var salesCurrency = UppercaseOrEmpty(_customerSalesCurrency);

        if (salesCurrency.Length != 0 && (salesCurrency.Length != 3 || !salesCurrency.All(char.IsAsciiLetter)))
        {
            await SetActionProblemAsync(Missing("salesCurrencyCode", UiText.T("Enter a three-letter ISO currency code, or leave it blank.")));
            return;
        }

        var creditLimitReference = _customerCreditLimitReference.Trim();

        if (creditLimitReference.Length > 64)
        {
            await SetActionProblemAsync(Missing("creditLimitReference", UiText.T("Keep the credit limit reference to 64 characters or fewer.")));
            return;
        }

        _busy = true;

        var result = await Api.PutAsync<CustomerProfile>(
            $"business-partners/{selected.Id}/customer-profile",
            new
            {
                legalEntityId = entityId,
                creditLimit,
                paymentTermCode = NullIfEmpty(_customerTermCode),
                taxCode = NullIfEmpty(_customerTaxCode),
                salesCurrencyCode = salesCurrency.Length == 0 ? null : salesCurrency,
                priceListId = _customerPriceListId,
                creditLimitReference = NullIfEmpty(creditLimitReference),
                isActive = _customerActive,
            },
            _customerProfile?.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Customer profile saved."));
        _customerProfile = result.Value;
        await CustomerProfileSaved.InvokeAsync(result.Value);
    }
    private async Task SaveSupplierProfileAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        if (_supplierEntityId is not { } entityId)
        {
            await SetActionProblemAsync(Missing("legalEntityId", UiText.T("Choose a legal entity.")));
            return;
        }

        var purchasingCurrency = UppercaseOrEmpty(_supplierPurchasingCurrency);

        if (purchasingCurrency.Length != 0 && (purchasingCurrency.Length != 3 || !purchasingCurrency.All(char.IsAsciiLetter)))
        {
            await SetActionProblemAsync(Missing("purchasingCurrencyCode", UiText.T("Enter a three-letter ISO currency code, or leave it blank.")));
            return;
        }

        _busy = true;

        var result = await Api.PutAsync<SupplierProfile>(
            $"business-partners/{selected.Id}/supplier-profile",
            new
            {
                legalEntityId = entityId,
                paymentTermCode = NullIfEmpty(_supplierTermCode),
                purchasingCurrencyCode = purchasingCurrency.Length == 0 ? null : purchasingCurrency,
                taxRegistrationId = _supplierTaxRegistrationId,
                isActive = _supplierActive,
            },
            _supplierProfile?.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Supplier profile saved."));
        _supplierProfile = result.Value;
        await SupplierProfileSaved.InvokeAsync(result.Value);
    }
    private IEnumerable<(string Code, string Name, bool IsActive)> TermOptions(string? currentCode)
    {
        var current = currentCode?.Trim().ToUpperInvariant();
        var options = Terms
            .Where(x => x.IsActive || string.Equals(x.Code, current, StringComparison.Ordinal))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .Select(x => (x.Code, x.Name, x.IsActive))
            .ToList();

        if (!string.IsNullOrWhiteSpace(current)
            && options.All(x => !string.Equals(x.Code, current, StringComparison.Ordinal)))
        {
            options.Add((current, UiText.T("Current payment term"), false));
        }

        return options;
    }
    private string EntityCode(Guid entityId) =>
        Entities.FirstOrDefault(x => x.Id == entityId)?.Code ?? entityId.ToString()[..8];
    private string PriceListLabel(Guid? priceListId) =>
        priceListId is { } id
            ? _customerPriceLists.FirstOrDefault(x => x.Id == id) is { } list
                ? $"{list.Code} · {list.Name}"
                : id.ToString()[..8]
            : UiText.T("None");
    private string TaxRegistrationLabel(Guid? registrationId) =>
        registrationId is { } id
            ? _taxes.FirstOrDefault(x => x.Id == id) is { } registration
                ? $"{registration.CountryCode} · {registration.TaxType} · {registration.Number}"
                : id.ToString()[..8]
            : UiText.T("None");
    private static string UppercaseOrEmpty(string value) =>
        value.Trim().ToUpperInvariant();
    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static bool TryMoney(string raw, out decimal value) =>
        decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value >= 0;
    private IEnumerable<PriceList> CustomerPriceListOptions =>
        _customerPriceLists
            .Where(x => x.IsActive || x.Id == _customerPriceListId)
            .OrderBy(x => x.Code, StringComparer.Ordinal);
    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
