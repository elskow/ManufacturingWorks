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

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class Partners
{
    private bool _loading = true;
    private bool _loadingDetail;
    private bool _createMode;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _termsProblem;
    private string? _success;

    private string _workspaceTab = "partners";
    private string _inspectorTab = "identity";

    private List<LegalEntity> _entities = [];
    private List<BusinessPartner> _partners = [];

    private IReadOnlyList<DistributionBar.Segment> PartnersByProfile =>
    [
        new(UiText.T("Customer"), _partners.Count(partner => partner.IsCustomer && !partner.IsSupplier), "accent"),
        new(UiText.T("Supplier"), _partners.Count(partner => partner.IsSupplier && !partner.IsCustomer), "ok"),
        new(UiText.T("Customer and supplier"), _partners.Count(partner => partner.IsCustomer && partner.IsSupplier), "muted")
    ];

    private List<PaymentTerms> _terms = [];

    private string _roleFilter = "all";
    private string _search = "";
    private string _activeFilter = "all";

    private Guid? _selectedPartnerId;
    private BusinessPartner? _selected;
    private List<PartnerAddress> _addresses = [];
    private List<PartnerContact> _contacts = [];
    private List<TaxRegistration> _taxes = [];
    private List<BusinessPartnerBankAccount> _bankAccounts = [];
    private CustomerProfile? _customerProfile;
    private SupplierProfile? _supplierProfile;

    private string _editName = "";
    private string _editCountry = "";
    private bool _editIsCustomer;
    private bool _editIsSupplier;
    private bool _editIsActive;

    private string _newCode = "";
    private string _newName = "";
    private string _newCountry = "";
    private bool _newIsCustomer = true;
    private bool _newIsSupplier = true;
    private Guid? _newLegalEntityId;
    private Guid? _editLegalEntityId;
    private string _newAddressRole = "billing";
    private Guid? _newAddressEntityId;
    private string _newAddressLine1 = "";
    private string _newAddressCity = "";
    private string _newAddressPostal = "";
    private string _newAddressCountry = "";
    private bool _newAddressBilling;
    private bool _newAddressShipping;
    private string _newContactName = "";
    private string _newContactEmail = "";
    private string _newContactPhone = "";

    private string _addressRole = "billing";
    private Guid? _addressEntityId;
    private string _addressLine1 = "";
    private string _addressLine2 = "";
    private string _addressCity = "";
    private string _addressPostal = "";
    private string _addressCountry = "";
    private bool _addressBilling;
    private bool _addressShipping;

    private bool _showInactiveAddresses;
    private Guid? _editingAddressId;
    private string _editAddressRole = "billing";
    private Guid? _editAddressEntityId;
    private string _editAddressLine1 = "";
    private string _editAddressLine2 = "";
    private string _editAddressCity = "";
    private string _editAddressPostal = "";
    private string _editAddressCountry = "";
    private bool _editAddressBilling;
    private bool _editAddressShipping;
    private bool _editAddressActive = true;

    private string _contactName = "";
    private string _contactEmail = "";
    private string _contactPhone = "";
    private string _contactRole = "";

    private bool _showInactiveContacts;
    private Guid? _editingContactId;
    private string _editContactName = "";
    private string _editContactEmail = "";
    private string _editContactPhone = "";
    private string _editContactRole = "";
    private bool _editContactActive = true;

    private string _taxCountry = "";
    private string _taxType = "VAT";
    private string _taxNumber = "";

    private bool _showInactiveTaxes;
    private Guid? _editingTaxId;
    private string _editTaxCountry = "";
    private string _editTaxType = "VAT";
    private string _editTaxNumber = "";
    private bool _editTaxActive = true;

    private bool _showInactiveBankAccounts;
    private string _newBankName = "";
    private string _newBankAccountNumber = "";
    private string _newBankAccountHolderName = "";
    private string _newBankBranch = "";
    private string _newBankSwift = "";
    private string _newBankCurrency = "";
    private bool _newBankPrimary;
    private Guid? _editingBankAccountId;
    private int _editingBankAccountVersion;
    private string _editBankName = "";
    private string _editBankAccountNumber = "";
    private string _editBankAccountHolderName = "";
    private string _editBankBranch = "";
    private string _editBankSwift = "";
    private string _editBankCurrency = "";
    private bool _editBankPrimary;
    private bool _editBankActive = true;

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

    private string _newTermCode = "";
    private string _newTermName = "";
    private int _newTermNetDays = 30;
    private string _newTermRule = "invoice_date";
    private string _newTermDiscountDays = "";
    private string _newTermDiscountPercent = "";

    private bool _showInactiveTerms;
    private Guid? _editingTermId;
    private string _editTermName = "";
    private int _editTermNetDays = 30;
    private string _editTermRule = "invoice_date";
    private string _editTermDiscountDays = "";
    private string _editTermDiscountPercent = "";

    private bool _canManage => Session.HasPermission("masterdata.partner.manage");

    private bool _canManageTerms => Session.HasPermission("masterdata.payment-term.manage");

    private bool _canReadTerms => Session.HasPermission("masterdata.payment-term.read") || _canManageTerms;

    private IEnumerable<PartnerAddress> VisibleAddresses =>
        _addresses.Where(x => _showInactiveAddresses || x.IsActive);

    private IEnumerable<PartnerContact> VisibleContacts =>
        _contacts.Where(x => _showInactiveContacts || x.IsActive);

    private IEnumerable<TaxRegistration> VisibleTaxes =>
        _taxes.Where(x => _showInactiveTaxes || x.IsActive);

    private IEnumerable<BusinessPartnerBankAccount> VisibleBankAccounts =>
        _bankAccounts
            .Where(x => _showInactiveBankAccounts || x.IsActive)
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.BankName, StringComparer.Ordinal)
            .ThenBy(x => x.Id);

    private IEnumerable<PaymentTerms> VisibleTerms =>
        _terms.Where(x => _showInactiveTerms || x.IsActive);

    private IEnumerable<TaxRegistration> SelectableTaxRegistrations =>
        _taxes.Where(x => x.IsActive || x.Id == _supplierTaxRegistrationId);

    private bool HasPartnerFilters =>
        _roleFilter != "all"
        || _activeFilter != "all"
        || !string.IsNullOrWhiteSpace(_search);

    private IEnumerable<BusinessPartner> FilteredPartners =>
        _partners
            .Where(x => _activeFilter switch
            {
                "active" => x.IsActive,
                "inactive" => !x.IsActive,
                _ => true,
            })
            .Where(x => _roleFilter switch
            {
                "customer" => x.IsCustomer,
                "supplier" => x.IsSupplier,
                "both" => x.IsCustomer && x.IsSupplier,
                "none" => !x.IsCustomer && !x.IsSupplier,
                _ => true,
            })
            .Where(x => string.IsNullOrWhiteSpace(_search)
                || x.Code.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
                || x.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private void ToggleRoleFilter(string role)
    {
        _roleFilter = string.Equals(_roleFilter, role, StringComparison.Ordinal) ? "all" : role;
    }

    private void ResetPartnerFilters()
    {
        _roleFilter = "all";
        _activeFilter = "all";
        _search = "";
    }

    private void CloseModal()
    {
        _selected = null;
        _selectedPartnerId = null;
        _actionProblem = null;
        _editingAddressId = null;
        _editingContactId = null;
        _editingTaxId = null;
        _editingBankAccountId = null;
    }

    private async Task HandleRowKeyDownAsync(KeyboardEventArgs e, BusinessPartner partner)
    {
        if (e.Key is "Enter" or " ")
        {
            await SelectPartnerAsync(partner);
        }
    }


    protected override async Task OnInitializedAsync()
    {
        _createMode = IsCreatePath();
        Nav.LocationChanged += HandleLocationChanged;

        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadReferenceAsync();
        await LoadPartnersAsync();
        _loading = false;
    }

    private bool IsCreatePath() =>
        string.Equals(new Uri(Nav.Uri).AbsolutePath.TrimEnd('/'), "/partners/new", StringComparison.OrdinalIgnoreCase);

    private void HandleLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        _createMode = IsCreatePath();

        if (_createMode)
        {
            CloseModal();
        }

        _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        Nav.LocationChanged -= HandleLocationChanged;
    }

    private async Task LoadReferenceAsync()
    {
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value;

        await LoadTermsAsync();
    }

    private async Task LoadTermsAsync()
    {
        if (!_canReadTerms)
        {
            return;
        }

        var terms = await Api.GetAllAsync<PaymentTerms>("payment-terms");

        if (terms.Ok && terms.Value is not null)
        {
            _terms = terms.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
            _termsProblem = null;
        }
        else
        {
            _termsProblem = terms.Problem;
        }
    }

    private async Task LoadPartnersAsync()
    {
        _pageProblem = null;
        var result = await Api.GetAllAsync<BusinessPartner>("business-partners");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _partners = result.Value;
    }

    private async Task SelectPartnerAsync(BusinessPartner partner, bool resetTab = true)
    {
        _actionProblem = null;
        _success = null;
        _selectedPartnerId = partner.Id;
        _selected = partner;
        _editName = partner.Name;
        _editCountry = partner.CountryCode;
        _editIsCustomer = partner.IsCustomer;
        _editIsSupplier = partner.IsSupplier;
        _editIsActive = partner.IsActive;
        _editLegalEntityId = partner.LegalEntityId;
        _editingAddressId = null;
        _editingContactId = null;
        _editingTaxId = null;
        _editingBankAccountId = null;

        if (resetTab)
        {
            _inspectorTab = "identity";
        }

        _loadingDetail = true;
        StateHasChanged();

        await LoadPartnerDetailAsync(partner.Id);
        _loadingDetail = false;
    }

    private async Task LoadPartnerDetailAsync(Guid partnerId)
    {
        _addresses = [];
        _contacts = [];
        _taxes = [];
        _bankAccounts = [];
        _customerProfile = null;
        _supplierProfile = null;

        var addresses = await Api.GetAllAsync<PartnerAddress>($"business-partners/{partnerId}/addresses");
        var contacts = await Api.GetAllAsync<PartnerContact>($"business-partners/{partnerId}/contacts");
        var taxes = await Api.GetAllAsync<TaxRegistration>($"business-partners/{partnerId}/tax-registrations");
        var bankAccounts = await Api.GetAllAsync<BusinessPartnerBankAccount>($"business-partners/{partnerId}/bank-accounts");
        var defaultEntity = _entities.FirstOrDefault(x => x.Status == "active");

        if (!addresses.Ok || !contacts.Ok || !taxes.Ok || !bankAccounts.Ok)
        {
            _actionProblem = addresses.Problem ?? contacts.Problem ?? taxes.Problem ?? bankAccounts.Problem;
        }
        else
        {
            _addresses = addresses.Value ?? [];
            _contacts = contacts.Value ?? [];
            _taxes = taxes.Value ?? [];
            _bankAccounts = bankAccounts.Value ?? [];
        }

        _customerEntityId = defaultEntity?.Id;
        _supplierEntityId = defaultEntity?.Id;
        await LoadCustomerProfileAsync();
        await LoadSupplierProfileAsync();
    }

    private async Task LoadCustomerProfileAsync()
    {
        _customerProfile = null;
        _customerPriceLists = [];
        ResetCustomerForm();

        if (_selected is not { } selected || _customerEntityId is not { } entityId)
        {
            return;
        }

        var priceLists = await Api.GetAllAsync<PriceList>($"price-lists?legalEntityId={entityId}");

        if (priceLists.Ok && priceLists.Value is not null)
        {
            _customerPriceLists = priceLists.Value.ToList();
        }

        var result = await Api.GetAsync<CustomerProfile>(
            $"business-partners/{selected.Id}/customer-profile?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            if (result.Status is not (404 or 0)
                && result.Problem is { } problem
                && problem.Code is not ("PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_SETTINGS_SCOPE_INVALID"))
            {
                _actionProblem = problem;
            }

            return;
        }

        _customerProfile = result.Value;
        _customerEntityId = result.Value.LegalEntityId;
        _customerCreditLimit = result.Value.CreditLimit?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "";
        _customerTermCode = result.Value.PaymentTermCode ?? "";
        _customerTaxCode = result.Value.TaxCode ?? "";
        _customerSalesCurrency = result.Value.SalesCurrencyCode ?? "";
        _customerPriceListId = result.Value.PriceListId;
        _customerCreditLimitReference = result.Value.CreditLimitReference ?? "";
        _customerActive = result.Value.IsActive;
    }

    private async Task LoadSupplierProfileAsync()
    {
        _supplierProfile = null;
        ResetSupplierForm();

        if (_selected is not { } selected || _supplierEntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAsync<SupplierProfile>(
            $"business-partners/{selected.Id}/supplier-profile?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            if (result.Status is not (404 or 0)
                && result.Problem is { } problem
                && problem.Code is not ("PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_SETTINGS_SCOPE_INVALID"))
            {
                _actionProblem = problem;
            }

            return;
        }

        _supplierProfile = result.Value;
        _supplierEntityId = result.Value.LegalEntityId;
        _supplierTermCode = result.Value.PaymentTermCode ?? "";
        _supplierPurchasingCurrency = result.Value.PurchasingCurrencyCode ?? "";
        _supplierTaxRegistrationId = result.Value.TaxRegistrationId;
        _supplierActive = result.Value.IsActive;
    }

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

    private async Task CreatePartnerAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_newAddressEntityId is not null || !string.IsNullOrWhiteSpace(_newAddressLine1))
        {
            if (_newAddressEntityId is null
                || string.IsNullOrWhiteSpace(_newAddressLine1)
                || string.IsNullOrWhiteSpace(_newAddressCity)
                || _newAddressCountry.Trim().Length != 2)
            {
                _actionProblem = Missing("addresses", UiText.T("An address needs a legal entity, line 1, city, and a two-letter country code."));
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(_newContactName)
            && string.IsNullOrWhiteSpace(_newContactEmail)
            && string.IsNullOrWhiteSpace(_newContactPhone))
        {
            _actionProblem = Missing("contacts", UiText.T("A contact needs an email or a phone."));
            return;
        }

        _busy = true;

        var addresses = new List<object>();

        if (_newAddressEntityId is { } addressEntity)
        {
            addresses.Add(new
            {
                role = _newAddressRole,
                legalEntityId = addressEntity,
                line1 = _newAddressLine1.Trim(),
                city = _newAddressCity.Trim(),
                postalCode = NullIfEmpty(_newAddressPostal),
                countryCode = _newAddressCountry.Trim().ToUpperInvariant(),
                isDefault = _newAddressBilling || _newAddressShipping,
                isDefaultBilling = _newAddressBilling,
                isDefaultShipping = _newAddressShipping,
            });
        }

        var contacts = new List<object>();

        if (!string.IsNullOrWhiteSpace(_newContactName))
        {
            contacts.Add(new
            {
                name = _newContactName.Trim(),
                email = NullIfEmpty(_newContactEmail),
                phone = NullIfEmpty(_newContactPhone),
            });
        }

        var body = new Dictionary<string, object?>
        {
            ["code"] = _newCode.Trim().ToUpperInvariant(),
            ["name"] = _newName.Trim(),
            ["countryCode"] = _newCountry.Trim().ToUpperInvariant(),
            ["isCustomer"] = _newIsCustomer,
            ["isSupplier"] = _newIsSupplier,
        };

        if (_newLegalEntityId is { } linkedEntity)
        {
            body["legalEntityId"] = linkedEntity;
        }

        if (addresses.Count > 0)
        {
            body["addresses"] = addresses;
        }

        if (contacts.Count > 0)
        {
            body["contacts"] = contacts;
        }

        var result = await Api.PostAsync<BusinessPartner>("business-partners", body, idempotencyKey: NewKey("partner_create"));
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var created = result.Value;
        _newCode = "";
        _newName = "";
        _newCountry = "";
        _newAddressLine1 = "";
        _newAddressCity = "";
        _newAddressPostal = "";
        _newAddressCountry = "";
        _newAddressBilling = false;
        _newAddressShipping = false;
        _newContactName = "";
        _newContactEmail = "";
        _newContactPhone = "";
        _workspaceTab = "partners";

        await LoadPartnersAsync();
        Nav.NavigateTo("/partners");
        await SelectPartnerAsync(created);
        _success = UiText.T("Partner {0} created.", created.Code);
    }

    private async Task UpdatePartnerAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<BusinessPartner>(
            $"business-partners/{selected.Id}",
            new
            {
                name = _editName.Trim(),
                countryCode = _editCountry.Trim().ToUpperInvariant(),
                isCustomer = _editIsCustomer,
                isSupplier = _editIsSupplier,
                isActive = _editIsActive,
                legalEntityId = ApiNull.Guid(_editLegalEntityId),
            },
            selected.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await LoadPartnersAsync();
        await SelectPartnerAsync(result.Value, resetTab: false);
        _success = UiText.T("Partner {0} updated.", result.Value.Code);
    }

    private async Task CustomerEntityChangedAsync() => await LoadCustomerProfileAsync();

    private async Task SupplierEntityChangedAsync() => await LoadSupplierProfileAsync();

    private void OnAddressRoleChanged()
    {
        if (_addressRole != "billing")
        {
            _addressBilling = false;
        }

        if (_addressRole != "shipping")
        {
            _addressShipping = false;
        }
    }

    private async Task AddAddressAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected || _addressEntityId is null)
        {
            _actionProblem = Missing("legalEntityId", UiText.T("Choose a legal entity for the address."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_addressLine1)
            || string.IsNullOrWhiteSpace(_addressCity)
            || _addressCountry.Trim().Length != 2)
        {
            _actionProblem = Missing("addresses", UiText.T("An address needs line 1, city, and a two-letter country code."));
            return;
        }

        var isDefaultBilling = _addressRole == "billing" && _addressBilling;
        var isDefaultShipping = _addressRole == "shipping" && _addressShipping;

        _busy = true;

        var result = await Api.PostAsync<PartnerAddress>(
            $"business-partners/{selected.Id}/addresses",
            new
            {
                role = _addressRole,
                legalEntityId = _addressEntityId,
                line1 = _addressLine1.Trim(),
                line2 = NullIfEmpty(_addressLine2),
                city = _addressCity.Trim(),
                postalCode = NullIfEmpty(_addressPostal),
                countryCode = _addressCountry.Trim().ToUpperInvariant(),
                isDefault = isDefaultBilling || isDefaultShipping,
                isDefaultBilling,
                isDefaultShipping,
            },
            idempotencyKey: NewKey("partner_address"));

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Address stored.");
        _addressLine1 = "";
        _addressLine2 = "";
        _addressCity = "";
        _addressPostal = "";
        _addressCountry = "";
        _addressBilling = false;
        _addressShipping = false;
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task AddContactAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_contactName))
        {
            _actionProblem = Missing("name", UiText.T("Enter a contact name."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_contactEmail) && string.IsNullOrWhiteSpace(_contactPhone))
        {
            _actionProblem = Missing("contacts", UiText.T("A contact needs an email or a phone."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PartnerContact>(
            $"business-partners/{selected.Id}/contacts",
            new
            {
                name = _contactName.Trim(),
                email = NullIfEmpty(_contactEmail),
                phone = NullIfEmpty(_contactPhone),
                role = NullIfEmpty(_contactRole),
            },
            idempotencyKey: NewKey("partner_contact"));

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Contact stored.");
        _contactName = "";
        _contactEmail = "";
        _contactPhone = "";
        _contactRole = "";
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task AddTaxRegistrationAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        if (_taxCountry.Trim().Length != 2
            || string.IsNullOrWhiteSpace(_taxType)
            || string.IsNullOrWhiteSpace(_taxNumber))
        {
            _actionProblem = Missing("tax", UiText.T("A tax registration needs a two-letter country code, tax type, and number."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<TaxRegistration>(
            $"business-partners/{selected.Id}/tax-registrations",
            new
            {
                countryCode = _taxCountry.Trim().ToUpperInvariant(),
                taxType = _taxType,
                number = _taxNumber.Trim().ToUpperInvariant(),
            },
            idempotencyKey: NewKey("partner_tax"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Tax registration stored.");
        _taxCountry = "";
        _taxNumber = "";
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task SaveCustomerProfileAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        if (_customerEntityId is not { } entityId)
        {
            _actionProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        decimal? creditLimit = null;

        if (!string.IsNullOrWhiteSpace(_customerCreditLimit))
        {
            if (!TryMoney(_customerCreditLimit, out var parsed))
            {
                _actionProblem = Missing("creditLimit", UiText.T("Enter a credit limit of zero or more."));
                return;
            }

            creditLimit = parsed;
        }

        var salesCurrency = UppercaseOrEmpty(_customerSalesCurrency);

        if (salesCurrency.Length != 0 && (salesCurrency.Length != 3 || !salesCurrency.All(char.IsAsciiLetter)))
        {
            _actionProblem = Missing("salesCurrencyCode", UiText.T("Enter a three-letter ISO currency code, or leave it blank."));
            return;
        }

        var creditLimitReference = _customerCreditLimitReference.Trim();

        if (creditLimitReference.Length > 64)
        {
            _actionProblem = Missing("creditLimitReference", UiText.T("Keep the credit limit reference to 64 characters or fewer."));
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
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Customer profile saved.");
        _customerProfile = result.Value;
        await LoadPartnersAsync();
        _selected = _partners.FirstOrDefault(x => x.Id == selected.Id) ?? _selected;
    }

    private async Task SaveSupplierProfileAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        if (_supplierEntityId is not { } entityId)
        {
            _actionProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        var purchasingCurrency = UppercaseOrEmpty(_supplierPurchasingCurrency);

        if (purchasingCurrency.Length != 0 && (purchasingCurrency.Length != 3 || !purchasingCurrency.All(char.IsAsciiLetter)))
        {
            _actionProblem = Missing("purchasingCurrencyCode", UiText.T("Enter a three-letter ISO currency code, or leave it blank."));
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
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Supplier profile saved.");
        _supplierProfile = result.Value;
        await LoadPartnersAsync();
        _selected = _partners.FirstOrDefault(x => x.Id == selected.Id) ?? _selected;
    }

    private async Task CreatePaymentTermsAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_newTermNetDays is < 0 or > 365)
        {
            _actionProblem = Missing("netDays", UiText.T("Net days must be between 0 and 365."));
            return;
        }

        int? discountDays = null;
        decimal? discountPercent = null;
        var hasDays = !string.IsNullOrWhiteSpace(_newTermDiscountDays);
        var hasPercent = !string.IsNullOrWhiteSpace(_newTermDiscountPercent);

        if (hasDays != hasPercent)
        {
            _actionProblem = Missing("discount", UiText.T("Set both discount days and discount percent, or neither."));
            return;
        }

        if (hasDays)
        {
            if (!int.TryParse(_newTermDiscountDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
                || days < 0 || days > _newTermNetDays)
            {
                _actionProblem = Missing("discountDays", UiText.T("Discount days must be between zero and net days."));
                return;
            }

            if (!decimal.TryParse(_newTermDiscountPercent, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent)
                || percent < 0 || percent > 100)
            {
                _actionProblem = Missing("discountPercent", UiText.T("Discount percent must be between zero and 100."));
                return;
            }

            discountDays = days;
            discountPercent = percent;
        }

        _busy = true;

        var result = await Api.PostAsync<PaymentTerms>(
            "payment-terms",
            new
            {
                code = _newTermCode.Trim().ToUpperInvariant(),
                name = _newTermName.Trim(),
                netDays = _newTermNetDays,
                dueDateRule = _newTermRule,
                discountDays,
                discountPercent,
            },
            idempotencyKey: NewKey("payment_terms"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Payment terms {0} created.", result.Value.Code);
        _newTermCode = "";
        _newTermName = "";
        _newTermNetDays = 30;
        _newTermDiscountDays = "";
        _newTermDiscountPercent = "";

        await LoadTermsAsync();
    }

    private void ResetAddressEdit()
    {
        _editingAddressId = null;
        _editAddressRole = "billing";
        _editAddressEntityId = null;
        _editAddressLine1 = "";
        _editAddressLine2 = "";
        _editAddressCity = "";
        _editAddressPostal = "";
        _editAddressCountry = "";
        _editAddressBilling = false;
        _editAddressShipping = false;
        _editAddressActive = true;
    }

    private void StartEditAddress(PartnerAddress address)
    {
        _actionProblem = null;
        _success = null;
        _editingAddressId = address.Id;
        _editAddressRole = address.Role;
        _editAddressEntityId = address.LegalEntityId;
        _editAddressLine1 = address.Line1;
        _editAddressLine2 = address.Line2 ?? "";
        _editAddressCity = address.City;
        _editAddressPostal = address.PostalCode ?? "";
        _editAddressCountry = address.CountryCode;
        _editAddressBilling = address.IsDefaultBilling;
        _editAddressShipping = address.IsDefaultShipping;
        _editAddressActive = address.IsActive;
    }

    private void CancelEditAddress()
    {
        ResetAddressEdit();
        _actionProblem = null;
    }

    private void OnEditAddressRoleChanged()
    {
        if (_editAddressRole != "billing")
        {
            _editAddressBilling = false;
        }

        if (_editAddressRole != "shipping")
        {
            _editAddressShipping = false;
        }
    }

    private async Task SaveAddressAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected || _editingAddressId is not { } addressId)
        {
            return;
        }

        var existing = _addresses.FirstOrDefault(x => x.Id == addressId);

        if (existing is null)
        {
            ResetAddressEdit();
            return;
        }

        if (_editAddressEntityId is not { } legalEntityId)
        {
            _actionProblem = Missing("legalEntityId", UiText.T("Choose a legal entity for the address."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_editAddressLine1)
            || string.IsNullOrWhiteSpace(_editAddressCity)
            || _editAddressCountry.Trim().Length != 2)
        {
            _actionProblem = Missing("addresses", UiText.T("An address needs line 1, city, and a two-letter country code."));
            return;
        }

        var isDefaultBilling = _editAddressRole == "billing" && _editAddressBilling;
        var isDefaultShipping = _editAddressRole == "shipping" && _editAddressShipping;

        _busy = true;

        var result = await Api.PatchAsync<PartnerAddress>(
            $"business-partners/{selected.Id}/addresses/{addressId}",
            new
            {
                role = _editAddressRole,
                legalEntityId,
                line1 = _editAddressLine1.Trim(),
                line2 = NullIfEmpty(_editAddressLine2),
                city = _editAddressCity.Trim(),
                postalCode = NullIfEmpty(_editAddressPostal),
                countryCode = _editAddressCountry.Trim().ToUpperInvariant(),
                isDefault = isDefaultBilling || isDefaultShipping,
                isDefaultBilling,
                isDefaultShipping,
                isActive = _editAddressActive,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Address updated.");
        ResetAddressEdit();
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task DeactivateAddressAsync(PartnerAddress address)
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PartnerAddress>(
            $"business-partners/{selected.Id}/addresses/{address.Id}/deactivate",
            new { },
            ifMatch: address.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Address deactivated.");

        if (_editingAddressId == address.Id)
        {
            ResetAddressEdit();
        }

        await LoadPartnerDetailAsync(selected.Id);
    }

    private void ResetContactEdit()
    {
        _editingContactId = null;
        _editContactName = "";
        _editContactEmail = "";
        _editContactPhone = "";
        _editContactRole = "";
        _editContactActive = true;
    }

    private void StartEditContact(PartnerContact contact)
    {
        _actionProblem = null;
        _success = null;
        _editingContactId = contact.Id;
        _editContactName = contact.Name;
        _editContactEmail = contact.Email ?? "";
        _editContactPhone = contact.Phone ?? "";
        _editContactRole = contact.Role ?? "";
        _editContactActive = contact.IsActive;
    }

    private void CancelEditContact()
    {
        ResetContactEdit();
        _actionProblem = null;
    }

    private async Task SaveContactAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected || _editingContactId is not { } contactId)
        {
            return;
        }

        var existing = _contacts.FirstOrDefault(x => x.Id == contactId);

        if (existing is null)
        {
            ResetContactEdit();
            return;
        }

        if (string.IsNullOrWhiteSpace(_editContactName))
        {
            _actionProblem = Missing("name", UiText.T("Enter a contact name."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_editContactEmail) && string.IsNullOrWhiteSpace(_editContactPhone))
        {
            _actionProblem = Missing("contacts", UiText.T("A contact needs an email or a phone."));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<PartnerContact>(
            $"business-partners/{selected.Id}/contacts/{contactId}",
            new
            {
                name = _editContactName.Trim(),
                email = NullIfEmpty(_editContactEmail),
                phone = NullIfEmpty(_editContactPhone),
                role = NullIfEmpty(_editContactRole),
                isActive = _editContactActive,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Contact updated.");
        ResetContactEdit();
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task DeactivateContactAsync(PartnerContact contact)
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PartnerContact>(
            $"business-partners/{selected.Id}/contacts/{contact.Id}/deactivate",
            new { },
            ifMatch: contact.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Contact deactivated.");

        if (_editingContactId == contact.Id)
        {
            ResetContactEdit();
        }

        await LoadPartnerDetailAsync(selected.Id);
    }

    private void ResetTaxEdit()
    {
        _editingTaxId = null;
        _editTaxCountry = "";
        _editTaxType = "VAT";
        _editTaxNumber = "";
        _editTaxActive = true;
    }

    private void StartEditTax(TaxRegistration tax)
    {
        _actionProblem = null;
        _success = null;
        _editingTaxId = tax.Id;
        _editTaxCountry = tax.CountryCode;
        _editTaxType = tax.TaxType;
        _editTaxNumber = tax.Number;
        _editTaxActive = tax.IsActive;
    }

    private void CancelEditTax()
    {
        ResetTaxEdit();
        _actionProblem = null;
    }

    private async Task SaveTaxRegistrationAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected || _editingTaxId is not { } registrationId)
        {
            return;
        }

        var existing = _taxes.FirstOrDefault(x => x.Id == registrationId);

        if (existing is null)
        {
            ResetTaxEdit();
            return;
        }

        if (_editTaxCountry.Trim().Length != 2
            || string.IsNullOrWhiteSpace(_editTaxType)
            || string.IsNullOrWhiteSpace(_editTaxNumber))
        {
            _actionProblem = Missing("tax", UiText.T("A tax registration needs a two-letter country code, tax type, and number."));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<TaxRegistration>(
            $"business-partners/{selected.Id}/tax-registrations/{registrationId}",
            new
            {
                countryCode = _editTaxCountry.Trim().ToUpperInvariant(),
                taxType = _editTaxType,
                number = _editTaxNumber.Trim().ToUpperInvariant(),
                isActive = _editTaxActive,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Tax registration updated.");
        ResetTaxEdit();
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task DeactivateTaxRegistrationAsync(TaxRegistration tax)
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<TaxRegistration>(
            $"business-partners/{selected.Id}/tax-registrations/{tax.Id}/deactivate",
            new { },
            ifMatch: tax.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Tax registration deactivated.");

        if (_editingTaxId == tax.Id)
        {
            ResetTaxEdit();
        }

        await LoadPartnerDetailAsync(selected.Id);
    }

    private void ResetBankAccountEdit()
    {
        _editingBankAccountId = null;
        _editingBankAccountVersion = 0;
        _editBankName = "";
        _editBankAccountNumber = "";
        _editBankAccountHolderName = "";
        _editBankBranch = "";
        _editBankSwift = "";
        _editBankCurrency = "";
        _editBankPrimary = false;
        _editBankActive = true;
    }

    private void StartEditBankAccount(BusinessPartnerBankAccount account)
    {
        _actionProblem = null;
        _success = null;
        _editingBankAccountId = account.Id;
        _editingBankAccountVersion = account.Version;
        _editBankName = account.BankName;
        _editBankAccountNumber = account.AccountNumber;
        _editBankAccountHolderName = account.AccountHolderName;
        _editBankBranch = account.Branch ?? "";
        _editBankSwift = account.SwiftCode ?? "";
        _editBankCurrency = account.CurrencyCode ?? "";
        _editBankPrimary = account.IsPrimary;
        _editBankActive = account.IsActive;
    }

    private void CancelEditBankAccount()
    {
        ResetBankAccountEdit();
        _actionProblem = null;
    }

    private async Task CreateBankAccountAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_newBankName)
            || string.IsNullOrWhiteSpace(_newBankAccountNumber)
            || string.IsNullOrWhiteSpace(_newBankAccountHolderName))
        {
            _actionProblem = Missing("bankName", UiText.T("Bank name, account number, and account holder are required."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<BusinessPartnerBankAccount>(
            $"business-partners/{selected.Id}/bank-accounts",
            new
            {
                bankName = _newBankName.Trim(),
                accountNumber = _newBankAccountNumber.Trim(),
                accountHolderName = _newBankAccountHolderName.Trim(),
                branch = NullIfEmpty(_newBankBranch),
                swiftCode = NullIfEmpty(_newBankSwift),
                currencyCode = NullIfEmpty(_newBankCurrency),
                isPrimary = _newBankPrimary,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _newBankName = "";
        _newBankAccountNumber = "";
        _newBankAccountHolderName = "";
        _newBankBranch = "";
        _newBankSwift = "";
        _newBankCurrency = "";
        _newBankPrimary = false;
        _success = UiText.T("Bank account added.");
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task SaveBankAccountAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected || _editingBankAccountId is not { } bankAccountId)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_editBankName)
            || string.IsNullOrWhiteSpace(_editBankAccountNumber)
            || string.IsNullOrWhiteSpace(_editBankAccountHolderName))
        {
            _actionProblem = Missing("bankName", UiText.T("Bank name, account number, and account holder are required."));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<BusinessPartnerBankAccount>(
            $"business-partners/{selected.Id}/bank-accounts/{bankAccountId}",
            new
            {
                bankName = _editBankName.Trim(),
                accountNumber = _editBankAccountNumber.Trim(),
                accountHolderName = _editBankAccountHolderName.Trim(),
                branch = NullIfEmpty(_editBankBranch),
                swiftCode = NullIfEmpty(_editBankSwift),
                currencyCode = NullIfEmpty(_editBankCurrency),
                isPrimary = _editBankPrimary,
                isActive = _editBankActive,
            },
            _editingBankAccountVersion);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Bank account updated.");
        ResetBankAccountEdit();
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task SetBankAccountPrimaryAsync(BusinessPartnerBankAccount account)
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<BusinessPartnerBankAccount>(
            $"business-partners/{selected.Id}/bank-accounts/{account.Id}",
            new { isPrimary = true },
            account.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Primary bank account updated.");
        await LoadPartnerDetailAsync(selected.Id);
    }

    private async Task DeleteBankAccountAsync(BusinessPartnerBankAccount account)
    {
        _actionProblem = null;
        _success = null;

        if (_selected is not { } selected)
        {
            return;
        }

        _busy = true;
        var result = await Api.DeleteAsync(
            $"business-partners/{selected.Id}/bank-accounts/{account.Id}",
            account.Version);
        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Bank account deleted.");

        if (_editingBankAccountId == account.Id)
        {
            ResetBankAccountEdit();
        }

        await LoadPartnerDetailAsync(selected.Id);
    }

    private void StartEditTerm(PaymentTerms term)
    {
        _actionProblem = null;
        _success = null;
        _editingTermId = term.Id;
        _editTermName = term.Name;
        _editTermNetDays = term.NetDays;
        _editTermRule = term.DueDateRule;
        _editTermDiscountDays = term.DiscountDays?.ToString(CultureInfo.InvariantCulture) ?? "";
        _editTermDiscountPercent = term.DiscountPercent?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
    }

    private void CancelEditTerm()
    {
        _editingTermId = null;
        _actionProblem = null;
    }

    private async Task SaveTermAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_editingTermId is not { } termId)
        {
            return;
        }

        var existing = _terms.FirstOrDefault(x => x.Id == termId);

        if (existing is null)
        {
            _editingTermId = null;
            return;
        }

        var name = _editTermName.Trim();

        if (name.Length == 0)
        {
            _actionProblem = Missing("name", UiText.T("Enter a payment terms name."));
            return;
        }

        if (_editTermNetDays is < 0 or > 365)
        {
            _actionProblem = Missing("netDays", UiText.T("Net days must be between 0 and 365."));
            return;
        }

        int? discountDays = null;
        decimal? discountPercent = null;
        var hasDays = !string.IsNullOrWhiteSpace(_editTermDiscountDays);
        var hasPercent = !string.IsNullOrWhiteSpace(_editTermDiscountPercent);

        if (hasDays != hasPercent)
        {
            _actionProblem = Missing("discount", UiText.T("Set both discount days and discount percent, or neither."));
            return;
        }

        if (hasDays)
        {
            if (!int.TryParse(_editTermDiscountDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
                || days < 0 || days > _editTermNetDays)
            {
                _actionProblem = Missing("discountDays", UiText.T("Discount days must be between zero and net days."));
                return;
            }

            if (!decimal.TryParse(_editTermDiscountPercent, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent)
                || percent < 0 || percent > 100)
            {
                _actionProblem = Missing("discountPercent", UiText.T("Discount percent must be between zero and 100."));
                return;
            }

            discountDays = days;
            discountPercent = percent;
        }

        _busy = true;

        object discountDaysValue = discountDays is { } daysValue ? daysValue : ApiNull.Value;
        object discountPercentValue = discountPercent is { } percentValue ? percentValue : ApiNull.Value;
        var result = await Api.PatchAsync<PaymentTerms>(
            $"payment-terms/{existing.Id}",
            new
            {
                name,
                netDays = _editTermNetDays,
                dueDateRule = _editTermRule,
                discountDays = discountDaysValue,
                discountPercent = discountPercentValue,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Payment terms {0} updated.", result.Value.Code);
        _editingTermId = null;
        await LoadTermsAsync();
    }

    private async Task DeactivateTermAsync(PaymentTerms term)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<PaymentTerms>(
            $"payment-terms/{term.Id}/deactivate",
            new { },
            ifMatch: term.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Payment terms {0} deactivated.", result.Value.Code);

        if (_editingTermId == term.Id)
        {
            _editingTermId = null;
        }

        await LoadTermsAsync();
    }

    private IEnumerable<(string Code, string Name, bool IsActive)> TermOptions(string? currentCode)
    {
        var current = currentCode?.Trim().ToUpperInvariant();
        var options = _terms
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
        _entities.FirstOrDefault(x => x.Id == entityId)?.Code ?? entityId.ToString()[..8];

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

    private static string AddressDefaults(PartnerAddress address) =>
        address.IsDefaultBilling && address.IsDefaultShipping ? UiText.T("Billing · Shipping")
        : address.IsDefaultBilling ? UiText.T("Billing")
        : address.IsDefaultShipping ? UiText.T("Shipping")
        : address.IsDefault ? UiText.T("Default")
        : "—";

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryMoney(string raw, out decimal value) =>
        decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value >= 0;

    private IEnumerable<PriceList> CustomerPriceListOptions =>
        _customerPriceLists
            .Where(x => x.IsActive || x.Id == _customerPriceListId)
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}