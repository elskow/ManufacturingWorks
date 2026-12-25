using System.Globalization;
using Microsoft.Extensions.Options;

namespace ManufacturingWorks.Api.Demo;

public sealed class DemoWorkspaceSeeder(
    IConfiguration configuration,
    IOptions<DemoOptions> options,
    ILogger<DemoWorkspaceSeeder> logger)
{
    public async Task RunAsync(ICollection<string> urls)
    {
        var bootstrapEmail = configuration["Bootstrap:Email"];
        var bootstrapPassword = configuration["Bootstrap:Password"];

        if (string.IsNullOrWhiteSpace(bootstrapEmail) || string.IsNullOrWhiteSpace(bootstrapPassword))
        {
            logger.LogInformation("Demo seed skipped: bootstrap operator is not available.");
            return;
        }

        using var run = new DemoRun(ResolveBaseAddress(urls), options.Value, logger);
        await run.ExecuteAsync(bootstrapEmail, bootstrapPassword);
    }

    private static Uri ResolveBaseAddress(ICollection<string> urls)
    {
        var configured = urls.FirstOrDefault(url => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            ?? "http://127.0.0.1:8080";

        var normalized = configured
            .Replace("0.0.0.0", "127.0.0.1", StringComparison.Ordinal)
            .Replace("[::]", "127.0.0.1", StringComparison.Ordinal)
            .Replace("+", "127.0.0.1", StringComparison.Ordinal);

        return new Uri(normalized, UriKind.Absolute);
    }

    private sealed class DemoRun : IDisposable
    {
        private readonly DemoApi _operatorApi;
        private readonly DemoApi _operatorTenant;
        private readonly DemoApi _demo;
        private readonly DemoApi _approver;
        private readonly DemoOptions _options;
        private readonly ILogger _logger;
        private readonly Uri _baseAddress;
        private readonly DemoState _state = new();
        private readonly DateOnly _todayOne;
        private readonly DateOnly _todayTwo;
        private readonly DateOnly _monthStartOne;

        private string _operatorEmail = "";
        private string _operatorPassword = "";

        public DemoRun(Uri baseAddress, DemoOptions demoOptions, ILogger demoLogger)
        {
            _operatorApi = new DemoApi(baseAddress);
            _operatorTenant = new DemoApi(baseAddress);
            _demo = new DemoApi(baseAddress);
            _approver = new DemoApi(baseAddress);
            _options = demoOptions;
            _logger = demoLogger;
            this._baseAddress = baseAddress;
            _todayOne = Today("Asia/Jakarta");
            _todayTwo = Today("Asia/Singapore");
            _monthStartOne = new DateOnly(_todayOne.Year, _todayOne.Month, 1);
        }

        public async Task ExecuteAsync(string email, string password)
        {
            _operatorEmail = email;
            _operatorPassword = password;

            try
            {
                await _operatorApi.SignInAsync(email, password, null, "platform");
            }
            catch (DemoException)
            {
                _logger.LogInformation("Demo seed skipped: bootstrap operator is not available.");
                return;
            }

            await RunPhaseAsync("accounts", SeedAccountsAsync);
            await RunPhaseAsync("structure", SeedStructureAsync);
            await RunPhaseAsync("master-data", SeedMasterDataAsync);
            await RunPhaseAsync("quality-plans", SeedQualityPlansAsync);
            await RunPhaseAsync("accounting-ready", WaitForAccountingProvisioningAsync);
            await RunPhaseAsync("procurement", SeedProcurementAsync);
            await RunPhaseAsync("manufacturing", SeedManufacturingAsync);
            await RunPhaseAsync("inventory", SeedInventoryAsync);
            await RunPhaseAsync("sales", SeedSalesAsync);
            await RunPhaseAsync("accounting", SeedAccountingAsync);
            await RunPhaseAsync("quality", SeedQualityAsync);
            await LogCompletionAsync();
        }

        public void Dispose()
        {
            _operatorApi.Dispose();
            _operatorTenant.Dispose();
            _demo.Dispose();
            _approver.Dispose();
        }

        private async Task SeedAccountsAsync()
        {
            var provisioned = await _operatorApi.PostAsync<ProvisioningResult>(
                "/api/v1/tenants",
                new
                {
                    legalName = _options.TenantName,
                    countryCode = "ID",
                    timeZone = "Asia/Jakarta",
                    baseCurrency = DemoRecipe.CurrencyOne
                },
                _options.TenantKey);

            _state.TenantId = provisioned.TenantId;
            _state.OrganizationId = provisioned.OrganizationId;
            _state.EntityOne = provisioned.LegalEntityId;

            await _operatorTenant.SignInAsync(_operatorEmail, _operatorPassword, _state.TenantId, "tenant");

            var entities = await _operatorTenant.GetAllAsync<LegalEntity>("/api/v1/legal-entities");
            var entityTwo = entities.FirstOrDefault(x => x.Code == "SG1");

            if (entityTwo is null)
            {
                var (created, problem) = await _operatorTenant.TryPostAsync<LegalEntity>(
                    "/api/v1/legal-entities",
                    new
                    {
                        organizationId = _state.OrganizationId,
                        code = "SG1",
                        name = "Nusantara Precision Pte Ltd",
                        countryCode = "SG",
                        timeZone = "Asia/Singapore",
                        baseCurrency = DemoRecipe.CurrencyTwo
                    });

                entityTwo = created
                    ?? (await _operatorTenant.GetAllAsync<LegalEntity>("/api/v1/legal-entities")).FirstOrDefault(x => x.Code == "SG1")
                    ?? throw new DemoException("POST", "/api/v1/legal-entities", problem ?? new DemoProblem(null, "The SG1 legal entity is missing.", 404));
            }

            _state.EntityTwo = entityTwo.Id;

            await EnsureUserAsync(_options.DemoEmail, _options.DemoPassword);
            await EnsureUserAsync(_options.ApproverEmail, _options.ApproverPassword);

            var memberships = await _operatorTenant.GetAllAsync<Membership>("/api/v1/memberships");
            _state.DemoUserId = memberships.FirstOrDefault(x => string.Equals(x.Email, _options.DemoEmail, StringComparison.OrdinalIgnoreCase))?.UserId
                ?? memberships.FirstOrDefault()?.UserId
                ?? Guid.Empty;
            _state.ApproverUserId = memberships.FirstOrDefault(x => string.Equals(x.Email, _options.ApproverEmail, StringComparison.OrdinalIgnoreCase))?.UserId
                ?? _state.DemoUserId;

            await _demo.SignInAsync(_options.DemoEmail, _options.DemoPassword, _state.TenantId, "tenant");
            await _approver.SignInAsync(_options.ApproverEmail, _options.ApproverPassword, _state.TenantId, "tenant");
        }

        private async Task EnsureUserAsync(string email, string password)
        {
            var memberships = await _operatorTenant.GetAllAsync<Membership>("/api/v1/memberships");

            if (memberships.Any(x => string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var (invitation, invitationProblem) = await _operatorTenant.TryPostAsync<InvitationCreated>(
                "/api/v1/user-invitations",
                new
                {
                    email,
                    scopeType = "tenant",
                    scopeId = (Guid?)_state.TenantId
                });

            DemoProblem? acceptProblem = invitationProblem;

            if (invitation is not null)
            {
                var (accepted, acceptedProblem) = await _operatorApi.TryPostAsync<Membership>(
                    $"/api/v1/user-invitations/{invitation.Id}/accept",
                    new { token = invitation.Token, password });

                acceptProblem = acceptedProblem;

                if (acceptedProblem is null && accepted is not null)
                {
                    var (_, grantProblem) = await _operatorTenant.TryPostAsync<RoleAssignmentCreated>(
                        "/api/v1/role-assignments",
                        new
                        {
                            userId = accepted.UserId,
                            membershipId = accepted.Id,
                            roleCode = "tenant-admin",
                            scopeType = "tenant",
                            scopeId = (Guid?)null,
                            effectiveFrom = DateTimeOffset.UtcNow
                        });

                    if (grantProblem is null || grantProblem.Code == "PLATFORM_ROLE_ASSIGNMENT_EXISTS")
                    {
                        return;
                    }

                    acceptProblem = grantProblem;
                }
            }

            if (acceptProblem?.Code == "PLATFORM_INVITATION_PENDING"
                && !await CanSignInAsync(email, password))
            {
                throw new DemoException("POST", "/api/v1/user-invitations", acceptProblem);
            }

            _ = await _operatorTenant.TryPostAsync<Membership>(
                "/api/v1/memberships",
                new { email, roleCode = "tenant-admin" });

            var refreshed = await _operatorTenant.GetAllAsync<Membership>("/api/v1/memberships");

            if (refreshed.Any(x => string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase)
                && x.Roles is not null
                && x.Roles.Contains("tenant-admin")))
            {
                return;
            }

            throw new DemoException(
                "POST",
                "/api/v1/user-invitations",
                acceptProblem ?? new DemoProblem(null, $"The demo membership for {email} is missing.", 409));
        }

        private async Task<bool> CanSignInAsync(string email, string password)
        {
            using var probe = new DemoApi(_baseAddress);

            try
            {
                await probe.SignInAsync(email, password, _state.TenantId, "tenant");
                return true;
            }
            catch (DemoException)
            {
                return false;
            }
        }

        private async Task SeedStructureAsync()
        {
            if (_state.TenantId == Guid.Empty)
            {
                return;
            }

            _state.FacilityOne = (await EnsureFacilityAsync(
                _state.EntityOne,
                "CIK",
                "Plant Cikarang",
                "Jl. Industri Selatan 5",
                "Cikarang",
                "17530",
                "ID")).Id;

            _state.FacilityTwo = (await EnsureFacilityAsync(
                _state.EntityTwo,
                "JUR",
                "Plant Jurong",
                "22 Tuas Avenue 8",
                "Singapore",
                "639245",
                "SG")).Id;

            var raw = await EnsureWarehouseAsync(_state.EntityOne, _state.FacilityOne, "RM", "Raw Material Store");
            _state.WarehouseRaw = raw.WarehouseId;
            _state.LocationRaw = raw.LocationId;

            var finished = await EnsureWarehouseAsync(_state.EntityOne, _state.FacilityOne, "FG", "Finished Goods Store");
            _state.WarehouseFinished = finished.WarehouseId;
            _state.LocationFinished = finished.LocationId;

            var singapore = await EnsureWarehouseAsync(_state.EntityTwo, _state.FacilityTwo, "SG-MAIN", "Singapore Main Store");
            _state.WarehouseTwo = singapore.WarehouseId;
            _state.LocationTwo = singapore.LocationId;

            foreach (var department in DemoRecipe.Departments)
            {
                var entityId = department.EntityKey == "two" ? _state.EntityTwo : _state.EntityOne;
                var created = await EnsureDepartmentAsync(entityId, department);
                _state.Departments[$"{department.EntityKey}:{department.Code}"] = created.Id;
            }
        }

        private async Task<Facility> EnsureFacilityAsync(
            Guid legalEntityId,
            string code,
            string name,
            string line1,
            string city,
            string postalCode,
            string countryCode)
        {
            var facilities = await _demo.GetAllAsync<Facility>("/api/v1/facilities");
            var existing = facilities.FirstOrDefault(x => x.LegalEntityId == legalEntityId && x.Code == code);

            if (existing is not null)
            {
                return existing;
            }

            var (created, problem) = await _demo.TryPostAsync<Facility>(
                "/api/v1/facilities",
                new
                {
                    legalEntityId,
                    code,
                    name,
                    address = new { line1, city, postalCode, countryCode }
                });

            return created
                ?? (await _demo.GetAllAsync<Facility>("/api/v1/facilities")).FirstOrDefault(x => x.LegalEntityId == legalEntityId && x.Code == code)
                ?? throw new DemoException("POST", "/api/v1/facilities", problem ?? new DemoProblem(null, "The facility is missing.", 500));
        }

        private async Task<(Guid WarehouseId, Guid LocationId)> EnsureWarehouseAsync(
            Guid legalEntityId,
            Guid facilityId,
            string code,
            string name)
        {
            var warehouses = await _demo.GetAllAsync<Warehouse>("/api/v1/warehouses");
            var warehouse = warehouses.FirstOrDefault(x => x.LegalEntityId == legalEntityId && x.Code == code);

            if (warehouse is null)
            {
                var (created, problem) = await _demo.TryPostAsync<Warehouse>(
                    "/api/v1/warehouses",
                    new { facilityId, legalEntityId, code, name });

                warehouse = created
                    ?? (await _demo.GetAllAsync<Warehouse>("/api/v1/warehouses")).FirstOrDefault(x => x.LegalEntityId == legalEntityId && x.Code == code)
                    ?? throw new DemoException("POST", "/api/v1/warehouses", problem ?? new DemoProblem(null, "The warehouse is missing.", 500));
            }

            var locations = await _demo.GetAllAsync<StorageLocation>($"/api/v1/warehouses/{warehouse.Id}/storage-locations");
            var location = locations.FirstOrDefault(x => x.IsDefault)
                ?? locations.FirstOrDefault(x => x.Code == "DEFAULT")
                ?? locations.FirstOrDefault()
                ?? throw new DemoException("GET", $"/api/v1/warehouses/{warehouse.Id}/storage-locations", new DemoProblem(null, "The warehouse carries no storage location.", 404));

            return (warehouse.Id, location.Id);
        }

        private async Task<Department> EnsureDepartmentAsync(Guid legalEntityId, DepartmentRecipe recipe)
        {
            var departments = await _demo.GetAllAsync<Department>("/api/v1/departments");
            var existing = departments.FirstOrDefault(x => x.LegalEntityId == legalEntityId && x.Code == recipe.Code);

            if (existing is not null)
            {
                return existing;
            }

            var (created, problem) = await _demo.TryPostAsync<Department>(
                "/api/v1/departments",
                new
                {
                    legalEntityId,
                    code = recipe.Code,
                    name = recipe.Name,
                    costCenterCode = recipe.CostCenter
                });

            return created
                ?? (await _demo.GetAllAsync<Department>("/api/v1/departments")).FirstOrDefault(x => x.LegalEntityId == legalEntityId && x.Code == recipe.Code)
                ?? throw new DemoException("POST", "/api/v1/departments", problem ?? new DemoProblem(null, "The department is missing.", 500));
        }

        private async Task SeedMasterDataAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            await EnsureTaxCodesAsync(_state.EntityOne, DemoRecipe.TaxCodesOne);
            await EnsureTaxCodesAsync(_state.EntityTwo, DemoRecipe.TaxCodesTwo);

            foreach (var uom in DemoRecipe.Uoms)
            {
                await EnsureUomAsync(uom);
            }

            foreach (var (code, name) in DemoRecipe.Categories)
            {
                await EnsureCategoryAsync(code, name);
            }

            foreach (var item in DemoRecipe.Items)
            {
                await EnsureItemAsync(item);
            }

            foreach (var setting in DemoRecipe.SettingsOne)
            {
                await EnsureItemSettingsAsync(_state.EntityOne, setting);
            }

            foreach (var setting in DemoRecipe.SettingsTwo)
            {
                await EnsureItemSettingsAsync(_state.EntityTwo, setting);
            }

            foreach (var term in DemoRecipe.PaymentTerms)
            {
                await EnsurePaymentTermAsync(term);
            }

            foreach (var partner in DemoRecipe.Partners)
            {
                await EnsurePartnerAsync(partner);
            }

            foreach (var conversion in DemoRecipe.UomConversions)
            {
                await EnsureUomConversionAsync(conversion);
            }

            foreach (var registration in DemoRecipe.TaxRegistrations)
            {
                await EnsureTaxRegistrationAsync(registration);
            }
        }

        private async Task EnsureUomConversionAsync(UomConversionRecipe recipe)
        {
            var conversions = await _demo.GetAllAsync<UomConversion>($"/api/v1/uoms/{recipe.BaseUom}/conversions");

            if (conversions.Any(x => x.ItemId == RequireItem(recipe.ItemCode) && x.ToUom == recipe.AlternateUom))
            {
                return;
            }

            var (created, problem) = await _demo.TryPostAsync<UomConversion>(
                $"/api/v1/uoms/{recipe.BaseUom}/conversions",
                new
                {
                    fromUom = recipe.BaseUom,
                    toUom = recipe.AlternateUom,
                    factor = recipe.Factor,
                    itemId = RequireItem(recipe.ItemCode)
                });

            if (created is not null)
            {
                return;
            }

            var refreshed = await _demo.GetAllAsync<UomConversion>($"/api/v1/uoms/{recipe.BaseUom}/conversions");

            if (!refreshed.Any(x => x.ItemId == RequireItem(recipe.ItemCode) && x.ToUom == recipe.AlternateUom))
            {
                throw new DemoException("POST", $"/api/v1/uoms/{recipe.BaseUom}/conversions", problem ?? new DemoProblem(null, "The unit conversion is missing.", 500));
            }
        }

        private async Task EnsureTaxRegistrationAsync(TaxRegistrationRecipe recipe)
        {
            var partnerId = RequirePartner(recipe.PartnerCode);
            var registrations = await _demo.GetAllAsync<TaxRegistration>($"/api/v1/business-partners/{partnerId}/tax-registrations");

            if (registrations.Any(x => x.CountryCode == recipe.CountryCode && x.TaxType == recipe.TaxType))
            {
                return;
            }

            var (created, problem) = await _demo.TryPostAsync<TaxRegistration>(
                $"/api/v1/business-partners/{partnerId}/tax-registrations",
                new
                {
                    countryCode = recipe.CountryCode,
                    taxType = recipe.TaxType,
                    number = recipe.Number
                });

            if (created is not null)
            {
                return;
            }

            var refreshed = await _demo.GetAllAsync<TaxRegistration>($"/api/v1/business-partners/{partnerId}/tax-registrations");

            if (!refreshed.Any(x => x.CountryCode == recipe.CountryCode && x.TaxType == recipe.TaxType))
            {
                throw new DemoException("POST", $"/api/v1/business-partners/{partnerId}/tax-registrations", problem ?? new DemoProblem(null, "The tax registration is missing.", 500));
            }
        }

        private async Task EnsureTaxCodesAsync(Guid legalEntityId, IReadOnlyList<TaxCodeRecipe> recipes)
        {
            var codes = await _demo.GetAllAsync<TaxCode>($"/api/v1/tax-codes?legalEntityId={legalEntityId}");

            foreach (var recipe in recipes)
            {
                if (codes.Any(x => x.LegalEntityId == legalEntityId && x.Code == recipe.Code))
                {
                    continue;
                }

                var (created, problem) = await _demo.TryPostAsync<TaxCode>(
                    "/api/v1/tax-codes",
                    new
                    {
                        legalEntityId,
                        code = recipe.Code,
                        rate = recipe.Rate,
                        kind = recipe.Kind
                    });

                if (created is not null)
                {
                    continue;
                }

                var refreshed = await _demo.GetAllAsync<TaxCode>($"/api/v1/tax-codes?legalEntityId={legalEntityId}");

                if (!refreshed.Any(x => x.LegalEntityId == legalEntityId && x.Code == recipe.Code))
                {
                    throw new DemoException("POST", "/api/v1/tax-codes", problem ?? new DemoProblem(null, "The tax code is missing.", 500));
                }
            }
        }

        private async Task EnsureUomAsync(string code)
        {
            var uoms = await _demo.GetAllAsync<Uom>("/api/v1/uoms");

            if (uoms.Any(x => x.Code == code))
            {
                return;
            }

            var (created, problem) = await _demo.TryPostAsync<Uom>("/api/v1/uoms", new { code, name = code });

            if (created is not null)
            {
                return;
            }

            if (!(await _demo.GetAllAsync<Uom>("/api/v1/uoms")).Any(x => x.Code == code))
            {
                throw new DemoException("POST", "/api/v1/uoms", problem ?? new DemoProblem(null, "The unit is missing.", 500));
            }
        }

        private async Task EnsureCategoryAsync(string code, string name)
        {
            var categories = await _demo.GetAllAsync<ItemCategory>("/api/v1/item-categories");

            if (categories.Any(x => x.Code == code))
            {
                return;
            }

            var (created, problem) = await _demo.TryPostAsync<ItemCategory>("/api/v1/item-categories", new { code, name });

            if (created is not null)
            {
                return;
            }

            if (!(await _demo.GetAllAsync<ItemCategory>("/api/v1/item-categories")).Any(x => x.Code == code))
            {
                throw new DemoException("POST", "/api/v1/item-categories", problem ?? new DemoProblem(null, "The category is missing.", 500));
            }
        }

        private async Task EnsureItemAsync(ItemRecipe recipe)
        {
            var items = await _demo.GetAllAsync<Item>("/api/v1/items");
            var existing = items.FirstOrDefault(x => x.Code == recipe.Code);

            if (existing is not null)
            {
                _state.Items[recipe.Code] = existing.Id;
                return;
            }

            var (created, problem) = await _demo.TryPostAsync<Item>(
                "/api/v1/items",
                new
                {
                    code = recipe.Code,
                    name = recipe.Name,
                    itemType = recipe.ItemType,
                    baseUom = recipe.Uom,
                    trackingPolicy = recipe.TrackingPolicy
                });

            created ??= (await _demo.GetAllAsync<Item>("/api/v1/items")).FirstOrDefault(x => x.Code == recipe.Code)
                ?? throw new DemoException("POST", "/api/v1/items", problem ?? new DemoProblem(null, "The item is missing.", 500));

            _state.Items[recipe.Code] = created.Id;
        }

        private async Task EnsureItemSettingsAsync(Guid legalEntityId, ItemSettingRecipe recipe)
        {
            var existing = await _demo.TryGetAsync<ItemSettingsView>(
                $"/api/v1/items/{RequireItem(recipe.ItemCode)}/company-settings/{legalEntityId}");

            if (existing is not null)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Put,
                $"/api/v1/items/{RequireItem(recipe.ItemCode)}/company-settings/{legalEntityId}",
                new
                {
                    purchasable = recipe.Purchasable,
                    sellable = recipe.Sellable,
                    stockManaged = recipe.StockManaged,
                    defaultTaxCode = recipe.TaxCode
                });
        }

        private async Task EnsurePaymentTermAsync(PaymentTermRecipe recipe)
        {
            var terms = await _demo.GetAllAsync<PaymentTerm>("/api/v1/payment-terms");

            if (terms.Any(x => x.Code == recipe.Code))
            {
                return;
            }

            var (created, problem) = await _demo.TryPostAsync<PaymentTerm>(
                "/api/v1/payment-terms",
                new
                {
                    code = recipe.Code,
                    name = recipe.Name,
                    netDays = recipe.NetDays,
                    dueDateRule = "invoice_date"
                });

            if (created is not null)
            {
                return;
            }

            if (!(await _demo.GetAllAsync<PaymentTerm>("/api/v1/payment-terms")).Any(x => x.Code == recipe.Code))
            {
                throw new DemoException("POST", "/api/v1/payment-terms", problem ?? new DemoProblem(null, "The payment term is missing.", 500));
            }
        }

        private async Task EnsurePartnerAsync(PartnerRecipe recipe)
        {
            var legalEntityId = recipe.Entity == 2 ? _state.EntityTwo : _state.EntityOne;
            var partners = await _demo.GetAllAsync<BusinessPartner>("/api/v1/business-partners");
            var partner = partners.FirstOrDefault(x => x.Code == recipe.Code);

            if (partner is null)
            {
                var (created, problem) = await _demo.TryPostAsync<BusinessPartner>(
                    "/api/v1/business-partners",
                    new
                    {
                        code = recipe.Code,
                        name = recipe.Name,
                        countryCode = recipe.CountryCode,
                        isCustomer = recipe.IsCustomer,
                        isSupplier = recipe.IsSupplier,
                        addresses = new[]
                        {
                            new
                            {
                                role = "billing",
                                legalEntityId,
                                line1 = recipe.AddressLine,
                                city = recipe.City,
                                postalCode = recipe.PostalCode,
                                countryCode = recipe.CountryCode,
                                isDefault = true
                            }
                        },
                        contacts = new[]
                        {
                            new
                            {
                                name = recipe.ContactName,
                                email = recipe.ContactEmail,
                                phone = recipe.ContactPhone,
                                role = recipe.ContactRole
                            }
                        }
                    });

                partner = created
                    ?? (await _demo.GetAllAsync<BusinessPartner>("/api/v1/business-partners")).FirstOrDefault(x => x.Code == recipe.Code)
                    ?? throw new DemoException("POST", "/api/v1/business-partners", problem ?? new DemoProblem(null, "The partner is missing.", 500));
            }

            _state.Partners[recipe.Code] = partner.Id;

            if (recipe.IsCustomer)
            {
                await EnsureCustomerProfileAsync(partner.Id, legalEntityId, recipe);
            }

            if (recipe.IsSupplier)
            {
                await EnsureSupplierProfileAsync(partner.Id, legalEntityId, recipe);
            }
        }

        private async Task EnsureCustomerProfileAsync(Guid partnerId, Guid legalEntityId, PartnerRecipe recipe)
        {
            var existing = await _demo.TryGetAsync<PartnerProfile>(
                $"/api/v1/business-partners/{partnerId}/customer-profile?legalEntityId={legalEntityId}");

            if (existing is not null)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Put,
                $"/api/v1/business-partners/{partnerId}/customer-profile",
                new
                {
                    legalEntityId,
                    creditLimit = recipe.CreditLimit,
                    paymentTermCode = recipe.PaymentTermCode,
                    isActive = true
                });
        }

        private async Task EnsureSupplierProfileAsync(Guid partnerId, Guid legalEntityId, PartnerRecipe recipe)
        {
            var existing = await _demo.TryGetAsync<PartnerProfile>(
                $"/api/v1/business-partners/{partnerId}/supplier-profile?legalEntityId={legalEntityId}");

            if (existing is not null)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Put,
                $"/api/v1/business-partners/{partnerId}/supplier-profile",
                new
                {
                    legalEntityId,
                    paymentTermCode = recipe.PaymentTermCode,
                    isActive = true
                });
        }

        private async Task SeedQualityPlansAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            var plans = await _demo.GetAllAsync<InspectionPlan>($"/api/v1/inspection-plans?legalEntityId={_state.EntityOne}");

            foreach (var recipe in DemoRecipe.QualityPlans)
            {
                var itemId = RequireItem(recipe.ItemCode);

                if (plans.Any(x => x.LegalEntityId == _state.EntityOne && x.ItemId == itemId && x.SourceType == recipe.SourceType))
                {
                    continue;
                }

                var (created, problem) = await _demo.TryPostAsync<InspectionPlan>(
                    "/api/v1/inspection-plans",
                    new
                    {
                        itemId,
                        legalEntityId = _state.EntityOne,
                        sourceType = recipe.SourceType,
                        samplingRule = recipe.SamplingRule,
                        characteristics = recipe.Characteristics.Select(characteristic => new
                        {
                            code = characteristic.Code,
                            uom = characteristic.Uom,
                            lowerLimit = characteristic.LowerLimit,
                            upperLimit = characteristic.UpperLimit,
                            precision = characteristic.Precision
                        })
                    });

                if (created is null)
                {
                    var refreshed = await _demo.GetAllAsync<InspectionPlan>($"/api/v1/inspection-plans?legalEntityId={_state.EntityOne}");

                    if (!refreshed.Any(x => x.LegalEntityId == _state.EntityOne && x.ItemId == itemId && x.SourceType == recipe.SourceType))
                    {
                        throw new DemoException("POST", "/api/v1/inspection-plans", problem ?? new DemoProblem(null, "The inspection plan is missing.", 500));
                    }
                }
            }
        }

        private async Task WaitForAccountingProvisioningAsync()
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);

            while (true)
            {
                var one = await _demo.GetAllAsync<FiscalPeriod>($"/api/v1/fiscal-periods?legalEntityId={_state.EntityOne}");
                var two = await _demo.GetAllAsync<FiscalPeriod>($"/api/v1/fiscal-periods?legalEntityId={_state.EntityTwo}");

                if (one.Count > 0 && two.Count > 0)
                {
                    return;
                }

                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new DemoException(
                        "GET",
                        "/api/v1/fiscal-periods",
                        new DemoProblem(null, "Accounting periods were not provisioned for the demo legal entities.", 500));
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200));
            }
        }

        private async Task SeedProcurementAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            foreach (var recipe in DemoRecipe.Purchases)
            {
                await RunPurchaseAsync(recipe);
            }

            foreach (var recipe in DemoRecipe.RfqPurchases)
            {
                await RunRfqPurchaseAsync(recipe);
            }

            await RunOpenRfqAsync(DemoRecipe.OpenRfq);
            await EnsurePurchaseReturnAsync();
            await EnsureSubmittedRequisitionAsync();
        }

        private async Task RunOpenRfqAsync(OpenRfqRecipe recipe)
        {
            var legalEntityId = recipe.Entity == 2 ? _state.EntityTwo : _state.EntityOne;
            var entityKey = recipe.Entity == 2 ? "two" : "one";
            var currency = recipe.Entity == 2 ? DemoRecipe.CurrencyTwo : DemoRecipe.CurrencyOne;
            var today = TodayFor(legalEntityId);

            var requisition = await EnsureRequisitionAsync(
                legalEntityId,
                entityKey,
                recipe.RequisitionKey,
                recipe.ItemCode,
                recipe.Quantity,
                recipe.QuotedUnitPrice,
                recipe.Uom);

            var approved = await ApproveRequisitionAsync(requisition);
            var itemId = RequireItem(recipe.ItemCode);
            var requisitionLine = approved.Lines![0];
            var rfqs = await _demo.GetAllAsync<Rfq>($"/api/v1/rfqs?legalEntityId={legalEntityId}");
            var rfq = rfqs.FirstOrDefault(x => x.Lines?.Any(line => line.PurchaseRequisitionLineId == requisitionLine.Id) == true);

            if (rfq is null)
            {
                var (created, problem) = await _demo.TryPostAsync<Rfq>(
                    "/api/v1/rfqs",
                    new
                    {
                        legalEntityId,
                        responseDeadline = DateTimeOffset.UtcNow.AddDays(7),
                        invitedSupplierIds = recipe.InvitedSupplierCodes.Select(RequirePartner).ToArray(),
                        lines = new[]
                        {
                            new
                            {
                                purchaseRequisitionLineId = requisitionLine.Id,
                                itemId,
                                quantity = Quantity(recipe.Quantity, recipe.Uom)
                            }
                        }
                    });

                rfq = created
                    ?? (await _demo.GetAllAsync<Rfq>($"/api/v1/rfqs?legalEntityId={legalEntityId}"))
                        .FirstOrDefault(x => x.Lines?.Any(line => line.PurchaseRequisitionLineId == requisitionLine.Id) == true)
                    ?? throw new DemoException("POST", "/api/v1/rfqs", problem ?? new DemoProblem(null, "The open RFQ is missing.", 500));
            }

            var quotedSupplierId = RequirePartner(recipe.QuotedSupplierCode);

            if (rfq.Quotations?.Any(x => x.SupplierId == quotedSupplierId) == true)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/rfqs/{rfq.Id}/quotations",
                new
                {
                    supplierId = quotedSupplierId,
                    rfqLineId = rfq.Lines![0].Id,
                    unitPrice = Money(recipe.QuotedUnitPrice, currency),
                    uom = recipe.Uom,
                    deliveryDate = Clamp(today.AddDays(10)),
                    paymentTermsCode = DemoRecipe.PaymentTermsNet30
                });
        }

        private async Task EnsurePurchaseReturnAsync()
        {
            var recipe = DemoRecipe.PurchaseReturn;
            var requisitions = await _demo.GetAllAsync<PurchaseRequisition>($"/api/v1/purchase-requisitions?legalEntityId={_state.EntityOne}");
            var requisition = requisitions.FirstOrDefault(x => x.PeggedDemandRef == recipe.RequisitionKey);

            if (requisition is null)
            {
                return;
            }

            var orders = await _demo.GetAllAsync<PurchaseOrder>($"/api/v1/purchase-orders?legalEntityId={_state.EntityOne}");
            var order = orders.FirstOrDefault(x => x.Source?.DocumentId == requisition.Id);

            if (order?.Lines is not { Count: > 0 })
            {
                return;
            }

            var existing = await _demo.GetAllAsync<PurchaseReturn>($"/api/v1/purchase-returns?purchaseOrderId={order.Id}");

            if (existing.Any(x => x.Status == "completed"))
            {
                return;
            }

            var balances = await _demo.GetAllAsync<StockBalance>(
                $"/api/v1/stock-balances?legalEntityId={_state.EntityOne}&itemId={RequireItem(recipe.ItemCode)}");
            var source = balances
                .Where(x => string.Equals(x.StockStatus, "available", StringComparison.Ordinal)
                    && ParseQuantity(x.Quantity.Value) >= recipe.Quantity)
                .OrderByDescending(x => x.WarehouseId == _state.WarehouseRaw
                    && x.StorageLocationId == _state.LocationRaw)
                .ThenByDescending(x => ParseQuantity(x.Quantity.Value))
                .FirstOrDefault();

            if (source is null)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                "/api/v1/purchase-returns",
                new
                {
                    purchaseOrderId = order.Id,
                    purchaseOrderLineId = order.Lines[0].Id,
                    quantity = Quantity(recipe.Quantity, recipe.Uom),
                    reasonCode = recipe.ReasonCode,
                    warehouseId = source.WarehouseId,
                    storageLocationId = source.StorageLocationId,
                    lotId = source.LotId
                },
                $"demo:purchase-return:{order.Id}");
        }

        private async Task RunPurchaseAsync(PurchaseRecipe recipe)
        {
            var requisition = await EnsureRequisitionAsync(
                _state.EntityOne,
                "one",
                recipe.RequisitionKey,
                recipe.ItemCode,
                recipe.Quantity,
                recipe.UnitPrice,
                recipe.Uom);

            var approved = await ApproveRequisitionAsync(requisition);
            var order = await EnsurePurchaseOrderAsync(approved, recipe.SupplierCode, recipe.UnitPrice);
            order = await IssuePurchaseOrderAsync(order);

            if (recipe.ReceiptQuantity is not { } receiptQuantity)
            {
                return;
            }

            var receipts = await _demo.GetAllAsync<GoodsReceipt>($"/api/v1/goods-receipts?purchaseOrderId={order.Id}");
            var receipt = receipts.FirstOrDefault();

            if (receipt is null)
            {
                order = await _demo.GetAsync<PurchaseOrder>($"/api/v1/purchase-orders/{order.Id}");

                if (order.Status is not ("issued" or "partially_received"))
                {
                    return;
                }

                if ((order.Lines ?? []).Sum(x => ParseQuantity(x.RemainingQuantity.Value)) <= 0m)
                {
                    return;
                }

                receipt = await EnsureGoodsReceiptAsync(order, receiptQuantity, recipe.LotPrefix, recipe.ItemCode);
            }
            else
            {
                CaptureReceiptLot(receipt, recipe.ItemCode);
            }

            if (recipe.QualityOutcome != "pass")
            {
                return;
            }

            await EnsureInspectionReleasedAsync(
                receipt.Id,
                recipe.ItemCode,
                "goods_receipt",
                recipe.ScrapQuantity);

            if (!recipe.Invoice)
            {
                return;
            }

            var invoice = await EnsureSupplierInvoiceAsync(order.Id);

            if (recipe.Pay)
            {
                await PaySupplierInvoiceAsync(invoice);
            }

            if (recipe.Close)
            {
                await ClosePurchaseOrderAsync(order.Id);
            }
        }

        private async Task RunRfqPurchaseAsync(RfqPurchaseRecipe recipe)
        {
            var legalEntityId = recipe.Entity == 2 ? _state.EntityTwo : _state.EntityOne;
            var entityKey = recipe.Entity == 2 ? "two" : "one";
            var currency = recipe.Entity == 2 ? DemoRecipe.CurrencyTwo : DemoRecipe.CurrencyOne;
            var today = recipe.Entity == 2 ? _todayTwo : _todayOne;

            var requisition = await EnsureRequisitionAsync(
                legalEntityId,
                entityKey,
                recipe.RequisitionKey,
                recipe.ItemCode,
                recipe.Quantity,
                recipe.UnitPrice,
                recipe.Uom);

            var approved = await ApproveRequisitionAsync(requisition);
            var supplierId = RequirePartner(recipe.SupplierCode);
            var itemId = RequireItem(recipe.ItemCode);
            var requisitionLineId = approved.Lines![0].Id;

            var rfqs = await _demo.GetAllAsync<Rfq>($"/api/v1/rfqs?legalEntityId={legalEntityId}");
            var rfq = rfqs.FirstOrDefault(x => x.Lines?.Any(line => line.PurchaseRequisitionLineId == requisitionLineId) == true);

            if (rfq is null)
            {
                var (created, problem) = await _demo.TryPostAsync<Rfq>(
                    "/api/v1/rfqs",
                    new
                    {
                        legalEntityId,
                        responseDeadline = DateTimeOffset.UtcNow.AddDays(7),
                        invitedSupplierIds = new[] { supplierId },
                        lines = new[]
                        {
                            new
                            {
                                purchaseRequisitionLineId = requisitionLineId,
                                itemId,
                                quantity = Quantity(recipe.Quantity, recipe.Uom)
                            }
                        }
                    });

                rfq = created
                    ?? (await _demo.GetAllAsync<Rfq>($"/api/v1/rfqs?legalEntityId={legalEntityId}"))
                        .FirstOrDefault(x => x.Lines?.Any(line => line.PurchaseRequisitionLineId == requisitionLineId) == true)
                    ?? throw new DemoException("POST", "/api/v1/rfqs", problem ?? new DemoProblem(null, "The RFQ is missing.", 500));
            }

            var rfqLine = rfq.Lines![0];
            Guid quotationId;

            if (rfq.Status == "issued")
            {
                if (rfq.Quotations?.Any(x => x.SupplierId == supplierId) != true)
                {
                    await _demo.SendAsync(
                        HttpMethod.Post,
                        $"/api/v1/rfqs/{rfq.Id}/quotations",
                        new
                        {
                            supplierId,
                            rfqLineId = rfqLine.Id,
                            unitPrice = Money(recipe.UnitPrice, currency),
                            uom = recipe.Uom,
                            deliveryDate = Clamp(today.AddDays(7)),
                            paymentTermsCode = DemoRecipe.PaymentTermsNet30
                        });
                }

                var comparison = await _demo.GetAsync<QuotationComparison>($"/api/v1/rfqs/{rfq.Id}/comparison");
                var ranking = comparison.Lines?
                    .SelectMany(line => line.Rankings ?? [])
                    .Where(x => x.Eligible && x.Rank == 1)
                    .FirstOrDefault()
                    ?? throw new DemoException("GET", $"/api/v1/rfqs/{rfq.Id}/comparison", new DemoProblem("PROCUREMENT_QUOTATION_MISSING", "The RFQ comparison carries no eligible quotation.", 404));
                quotationId = ranking.QuotationId;
            }
            else
            {
                quotationId = rfq.Quotations?
                    .FirstOrDefault(x => x.SupplierId == supplierId)?.SupplierQuotationId
                    ?? throw new DemoException("GET", $"/api/v1/rfqs/{rfq.Id}/quotations", new DemoProblem("PROCUREMENT_QUOTATION_MISSING", "The closed RFQ carries no supplier quotation.", 404));
            }

            var orders = await _demo.GetAllAsync<PurchaseOrder>($"/api/v1/purchase-orders?legalEntityId={legalEntityId}");

            if (!orders.Any(x => x.Source?.Type == "supplier_quotation" && x.Source.DocumentId == quotationId))
            {
                await _demo.SendAsync(
                    HttpMethod.Post,
                    "/api/v1/purchase-orders",
                    new
                    {
                        legalEntityId,
                        supplierId,
                        currency,
                        source = new
                        {
                            type = "supplier_quotation",
                            documentId = quotationId
                        },
                        paymentTermsCode = DemoRecipe.PaymentTermsNet30,
                        promisedDate = Clamp(today.AddDays(14)),
                        lines = new[]
                        {
                            new
                            {
                                itemId,
                                quantity = Quantity(recipe.Quantity, recipe.Uom),
                                unitPrice = Money(recipe.UnitPrice, currency)
                            }
                        }
                    });
            }

            if (rfq.Status == "issued")
            {
                await _demo.SendAsync(HttpMethod.Post, $"/api/v1/rfqs/{rfq.Id}/close", new { }, ifMatch: rfq.Version);
            }
        }

        private async Task EnsureSubmittedRequisitionAsync() =>
            await EnsureRequisitionAsync(
                _state.EntityOne,
                "one",
                "demo-pr-qa-01",
                "PK-FILM-500",
                100m,
                42_000m,
                "ROLL",
                10,
                estimatedPrice: true);

        private async Task<PurchaseRequisition> EnsureRequisitionAsync(
            Guid legalEntityId,
            string entityKey,
            string key,
            string itemCode,
            decimal quantity,
            decimal unitPrice,
            string uom,
            int requiredOffset = 10,
            bool estimatedPrice = true)
        {
            var requisitions = await _demo.GetAllAsync<PurchaseRequisition>($"/api/v1/purchase-requisitions?legalEntityId={legalEntityId}");
            var existing = requisitions.FirstOrDefault(x => x.PeggedDemandRef == key);

            if (existing is not null)
            {
                return existing;
            }

            var departmentId = RequireDepartment(entityKey, "PROC");
            var itemId = RequireItem(itemCode);
            var requiredDate = Clamp(TodayFor(legalEntityId).AddDays(requiredOffset));
            var currency = legalEntityId == _state.EntityTwo ? DemoRecipe.CurrencyTwo : DemoRecipe.CurrencyOne;

            object line = estimatedPrice
                ? new
                {
                    itemId,
                    quantity = Quantity(quantity, uom),
                    estimatedUnitPrice = Money(unitPrice, currency),
                    needDate = requiredDate
                }
                : new
                {
                    itemId,
                    quantity = Quantity(quantity, uom),
                    needDate = requiredDate
                };

            var (created, problem) = await _demo.TryPostAsync<PurchaseRequisition>(
                "/api/v1/purchase-requisitions",
                new
                {
                    legalEntityId,
                    departmentId,
                    requiredDate,
                    peggedDemandRef = key,
                    lines = new[] { line }
                });

            return created
                ?? (await _demo.GetAllAsync<PurchaseRequisition>($"/api/v1/purchase-requisitions?legalEntityId={legalEntityId}")).FirstOrDefault(x => x.PeggedDemandRef == key)
                ?? throw new DemoException("POST", "/api/v1/purchase-requisitions", problem ?? new DemoProblem(null, "The requisition is missing.", 500));
        }

        private async Task<PurchaseRequisition> ApproveRequisitionAsync(PurchaseRequisition requisition)
        {
            if (requisition.Status != "submitted")
            {
                return requisition;
            }

            return await _approver.PostAsync<PurchaseRequisition>(
                $"/api/v1/purchase-requisitions/{requisition.Id}/approve",
                new { decision = "approved" },
                ifMatch: requisition.Version);
        }

        private async Task<PurchaseOrder> EnsurePurchaseOrderAsync(
            PurchaseRequisition requisition,
            string supplierCode,
            decimal unitPrice)
        {
            var orders = await _demo.GetAllAsync<PurchaseOrder>($"/api/v1/purchase-orders?legalEntityId={requisition.LegalEntityId}");
            var existing = orders.FirstOrDefault(x => x.Source?.DocumentId == requisition.Id);

            if (existing is not null)
            {
                return existing;
            }

            var supplierId = RequirePartner(supplierCode);
            var line = requisition.Lines?[0]
                ?? throw new DemoException("GET", $"/api/v1/purchase-requisitions/{requisition.Id}", new DemoProblem(null, "The requisition carries no line.", 500));

            var currency = requisition.LegalEntityId == _state.EntityTwo ? DemoRecipe.CurrencyTwo : DemoRecipe.CurrencyOne;
            var promisedDate = Clamp(TodayFor(requisition.LegalEntityId).AddDays(14));

            var (created, problem) = await _demo.TryPostAsync<PurchaseOrder>(
                "/api/v1/purchase-orders",
                new
                {
                    legalEntityId = requisition.LegalEntityId,
                    supplierId,
                    currency,
                    source = new
                    {
                        type = "purchase_requisition",
                        documentId = requisition.Id,
                        documentNumber = requisition.DocumentNumber
                    },
                    paymentTermsCode = DemoRecipe.PaymentTermsNet30,
                    promisedDate,
                    lines = new[]
                    {
                        new
                        {
                            itemId = line.ItemId,
                            quantity = Quantity(ParseQuantity(line.Quantity.Value), line.Quantity.Uom),
                            taxCode = TaxCodeFor(line.ItemId, requisition.LegalEntityId),
                            promisedDate,
                            unitPrice = Money(unitPrice, currency)
                        }
                    }
                });

            return created
                ?? (await _demo.GetAllAsync<PurchaseOrder>($"/api/v1/purchase-orders?legalEntityId={requisition.LegalEntityId}")).FirstOrDefault(x => x.Source?.DocumentId == requisition.Id)
                ?? throw new DemoException("POST", "/api/v1/purchase-orders", problem ?? new DemoProblem(null, "The purchase order is missing.", 500));
        }

        private async Task<PurchaseOrder> IssuePurchaseOrderAsync(PurchaseOrder order)
        {
            if (order.Status == "draft")
            {
                order = await _demo.PostAsync<PurchaseOrder>(
                    $"/api/v1/purchase-orders/{order.Id}/submit",
                    new { },
                    ifMatch: order.Version);
            }

            if (order.Status == "pending_approval")
            {
                order = await _approver.PostAsync<PurchaseOrder>(
                    $"/api/v1/purchase-orders/{order.Id}/approve",
                    new { },
                    ifMatch: order.Version);
            }

            if (order.Status != "approved")
            {
                return order;
            }

            return await _approver.PostAsync<PurchaseOrder>(
                $"/api/v1/purchase-orders/{order.Id}/issue",
                new { },
                ifMatch: order.Version);
        }

        private async Task<GoodsReceipt> EnsureGoodsReceiptAsync(
            PurchaseOrder order,
            decimal quantity,
            string? lotPrefix,
            string itemCode)
        {
            var receipts = await _demo.GetAllAsync<GoodsReceipt>($"/api/v1/goods-receipts?purchaseOrderId={order.Id}");

            if (receipts.FirstOrDefault() is { } existing)
            {
                CaptureReceiptLot(existing, itemCode);
                return existing;
            }

            var line = order.Lines![0];
            var remaining = ParseQuantity(line.RemainingQuantity.Value);
            var requested = Math.Min(quantity, remaining);

            object receiptLine = lotPrefix is null
                ? new
                {
                    purchaseOrderLineId = line.Id,
                    quantity = Quantity(requested, line.Uom)
                }
                : new
                {
                    purchaseOrderLineId = line.Id,
                    quantity = Quantity(requested, line.Uom),
                    lotCode = DemoRecipe.LotCode(lotPrefix, _todayOne.Year)
                };

            var receipt = await _demo.PostAsync<GoodsReceipt>(
                "/api/v1/goods-receipts",
                new
                {
                    legalEntityId = order.LegalEntityId,
                    purchaseOrderId = order.Id,
                    warehouseId = _state.WarehouseRaw,
                    storageLocationId = _state.LocationRaw,
                    receivedAt = DateTimeOffset.UtcNow,
                    lines = new[] { receiptLine }
                },
                $"demo:receive:{order.Id}:{order.Version}");

            CaptureReceiptLot(receipt, itemCode);

            return receipt;
        }

        private void CaptureReceiptLot(GoodsReceipt receipt, string itemCode)
        {
            var lot = receipt.Lines?.FirstOrDefault(x => x.ItemId == RequireItem(itemCode) && x.LotId is not null);

            if (lot?.LotId is { } lotId)
            {
                _state.Lots[itemCode] = lotId;
            }
        }

        private async Task EnsureInspectionReleasedAsync(
            Guid sourceDocumentId,
            string itemCode,
            string sourceType,
            decimal scrapQuantity)
        {
            var planRecipe = DemoRecipe.QualityPlans.FirstOrDefault(x => x.ItemCode == itemCode && x.SourceType == sourceType);

            if (planRecipe is null)
            {
                return;
            }

            var inspections = await _demo.GetAllAsync<Inspection>($"/api/v1/inspections?sourceDocumentId={sourceDocumentId}");
            var inspection = inspections.FirstOrDefault();

            if (inspection is null)
            {
                return;
            }

            foreach (var characteristic in planRecipe.Characteristics)
            {
                if (inspection.Status is "passed" or "failed")
                {
                    break;
                }

                if (inspection.Results?.Any(x => string.Equals(x.CharacteristicCode, characteristic.Code, StringComparison.OrdinalIgnoreCase)) == true)
                {
                    continue;
                }

                inspection = await _demo.PostAsync<Inspection>(
                    $"/api/v1/inspections/{inspection.Id}/results",
                    new
                    {
                        characteristicCode = characteristic.Code,
                        measuredValue = characteristic.MeasuredValue,
                        uom = characteristic.Uom,
                        passed = true
                    },
                    ifMatch: inspection.Version);
            }

            if (inspection.Status != "passed")
            {
                return;
            }

            var baseUom = RequireItemUom(itemCode);

            if (scrapQuantity > 0m)
            {
                await EnsureScrapAsync(inspection, scrapQuantity, baseUom);
            }

            var inspectedQuantity = ParseQuantity(inspection.Quantity?.Value ?? "0");
            var releaseQuantity = inspectedQuantity - scrapQuantity;

            if (releaseQuantity <= 0m)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/inspections/{inspection.Id}/release",
                new
                {
                    decision = "accept",
                    quantity = Quantity(releaseQuantity, inspection.Quantity?.Uom ?? baseUom),
                    appliesToStockStatus = "available"
                },
                $"demo:release:{inspection.Id}",
                inspection.Version);
        }

        private async Task EnsureScrapAsync(Inspection inspection, decimal quantity, string uom)
        {
            var nonconformances = await _demo.GetAllAsync<Nonconformance>($"/api/v1/nonconformances?legalEntityId={inspection.LegalEntityId}");
            var nonconformance = nonconformances.FirstOrDefault(x => x.InspectionId == inspection.Id);

            if (nonconformance is null)
            {
                var (created, problem) = await _demo.TryPostAsync<Nonconformance>(
                    "/api/v1/nonconformances",
                    new
                    {
                        itemId = inspection.ItemId,
                        legalEntityId = inspection.LegalEntityId,
                        inspectionId = inspection.Id,
                        lotId = inspection.LotId,
                        quantityAffected = Quantity(quantity, uom),
                        reasonCode = "DAMAGED",
                        detectedAt = DateTimeOffset.UtcNow
                    });

                nonconformance = created
                    ?? nonconformances.FirstOrDefault(x => x.InspectionId == inspection.Id)
                    ?? throw new DemoException("POST", "/api/v1/nonconformances", problem ?? new DemoProblem(null, "The nonconformance is missing.", 500));
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/nonconformances/{nonconformance.Id}/dispositions",
                new
                {
                    decision = "scrap",
                    quantity = Quantity(quantity, uom),
                    appliesToStockStatus = "scrap",
                    inspectionId = inspection.Id
                },
                $"demo:scrap:{nonconformance.Id}",
                nonconformance.Version);
        }

        private async Task<SupplierInvoice> EnsureSupplierInvoiceAsync(Guid purchaseOrderId)
        {
            var order = await _demo.GetAsync<PurchaseOrder>($"/api/v1/purchase-orders/{purchaseOrderId}");
            var supplierInvoiceNumber = $"SUP-{order.DocumentNumber}";
            var invoices = await _demo.GetAllAsync<SupplierInvoice>($"/api/v1/supplier-invoices?legalEntityId={order.LegalEntityId}&supplierId={order.SupplierId}");
            var invoice = invoices.FirstOrDefault(x => x.SupplierInvoiceNumber == supplierInvoiceNumber);

            if (invoice is null)
            {
                var receipts = await _demo.GetAllAsync<GoodsReceipt>($"/api/v1/goods-receipts?purchaseOrderId={order.Id}");
                var receipt = receipts.FirstOrDefault()
                    ?? throw new DemoException("GET", $"/api/v1/goods-receipts?purchaseOrderId={order.Id}", new DemoProblem(null, "The goods receipt is missing.", 404));

                var lines = (order.Lines ?? [])
                    .Where(x => ParseQuantity(x.ReceivedQuantity.Value) - ParseQuantity(x.InvoicedQuantity.Value) > 0m)
                    .Select(x => new
                    {
                        itemId = x.ItemId,
                        quantity = ParseQuantity(x.ReceivedQuantity.Value) - ParseQuantity(x.InvoicedQuantity.Value),
                        uom = x.Uom,
                        unitPrice = Money(ParseQuantity(x.UnitPrice.Amount), order.Currency),
                        taxCode = x.TaxCode,
                        accountRole = "gr_ir"
                    })
                    .ToList();

                invoice = await _demo.PostAsync<SupplierInvoice>(
                    "/api/v1/supplier-invoices",
                    new
                    {
                        supplierId = order.SupplierId,
                        supplierInvoiceNumber,
                        legalEntityId = order.LegalEntityId,
                        purchaseOrderId = order.Id,
                        goodsReceiptId = receipt.Id,
                        matchReferenceId = receipt.Id,
                        invoiceDate = _todayOne,
                        dueDate = _todayOne.AddDays(30),
                        paymentTerms = order.PaymentTermsCode ?? DemoRecipe.PaymentTermsNet30,
                        currency = order.Currency,
                        lines
                    },
                    $"demo:supplier-invoice:{order.Id}");
            }

            if (invoice.Status == "posted")
            {
                return invoice;
            }

            return await _demo.PostAsync<SupplierInvoice>(
                $"/api/v1/supplier-invoices/{invoice.Id}/post",
                new { },
                $"demo:supplier-invoice-post:{invoice.Id}",
                invoice.Version);
        }

        private async Task PaySupplierInvoiceAsync(SupplierInvoice invoice)
        {
            var outstanding = ParseQuantity(invoice.OutstandingAmount.Amount);

            if (outstanding <= 0m)
            {
                return;
            }

            var payment = await _demo.PostAsync<SupplierPayment>(
                "/api/v1/supplier-payments",
                new
                {
                    supplierId = invoice.SupplierId,
                    legalEntityId = _state.EntityOne,
                    bankAccountCode = DemoRecipe.BankAccountCode,
                    paymentDate = _todayOne,
                    currency = invoice.OutstandingAmount.Currency,
                    amount = Money(outstanding, invoice.OutstandingAmount.Currency),
                    allocations = new[]
                    {
                        new
                        {
                            supplierInvoiceId = invoice.Id,
                            amount = Money(outstanding, invoice.OutstandingAmount.Currency)
                        }
                    }
                },
                $"demo:supplier-payment:{invoice.Id}");

            if (payment.Status == "posted")
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/supplier-payments/{payment.Id}/post",
                new { },
                $"demo:supplier-payment-post:{payment.Id}",
                payment.Version);
        }

        private async Task ClosePurchaseOrderAsync(Guid purchaseOrderId)
        {
            var order = await _demo.GetAsync<PurchaseOrder>($"/api/v1/purchase-orders/{purchaseOrderId}");

            if (order.Status == "closed")
            {
                return;
            }

            if ((order.Lines ?? []).Any(x => ParseQuantity(x.RemainingQuantity.Value) > 0m))
            {
                return;
            }

            await _approver.SendAsync(
                HttpMethod.Post,
                $"/api/v1/purchase-orders/{order.Id}/close",
                new { },
                ifMatch: order.Version);
        }

        private async Task SeedManufacturingAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            foreach (var recipe in DemoRecipe.WorkCenters)
            {
                await EnsureWorkCenterAsync(recipe);
            }

            foreach (var recipe in DemoRecipe.Definitions)
            {
                await EnsureDefinitionAsync(recipe);
            }

            foreach (var recipe in DemoRecipe.Productions)
            {
                await EnsureProductionOrderAsync(recipe);
            }
        }

        private async Task SeedInventoryAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            foreach (var recipe in DemoRecipe.StockTransfers)
            {
                var transfer = await _demo.PostAsync<StockTransfer>(
                    "/api/v1/stock-transfers",
                    new
                    {
                        legalEntityId = _state.EntityOne,
                        itemId = RequireItem(recipe.ItemCode),
                        lotId = (Guid?)null,
                        quantity = Quantity(recipe.Quantity, RequireItemUom(recipe.ItemCode)),
                        fromWarehouseId = _state.WarehouseRaw,
                        fromStorageLocationId = _state.LocationRaw,
                        toWarehouseId = _state.WarehouseFinished,
                        toStorageLocationId = _state.LocationFinished
                    },
                    $"demo:transfer:{recipe.Key}");

                if (!recipe.Receive)
                {
                    continue;
                }

                await _demo.SendAsync(
                    HttpMethod.Post,
                    $"/api/v1/stock-transfers/{transfer.Id}/receive",
                    new { },
                    $"demo:transfer-receive:{recipe.Key}",
                    transfer.Version);
            }

            foreach (var recipe in DemoRecipe.StockAdjustments)
            {
                await _demo.SendAsync(
                    HttpMethod.Post,
                    "/api/v1/stock-adjustments",
                    new
                    {
                        legalEntityId = _state.EntityOne,
                        itemId = RequireItem(recipe.ItemCode),
                        warehouseId = _state.WarehouseRaw,
                        storageLocationId = _state.LocationRaw,
                        stockStatus = "available",
                        quantityDelta = Quantity(recipe.QuantityDelta, RequireItemUom(recipe.ItemCode)),
                        reasonCode = recipe.ReasonCode,
                        lotId = (Guid?)null,
                        serialId = (Guid?)null
                    },
                    $"demo:adjustment:{recipe.Key}");
            }

            var counts = (await _demo.GetAllAsync<CycleCount>(
                $"/api/v1/cycle-counts?legalEntityId={_state.EntityOne}")).ToList();

            foreach (var recipe in DemoRecipe.CycleCounts)
            {
                var itemId = RequireItem(recipe.ItemCode);
                var uom = RequireItemUom(recipe.ItemCode);
                var count = counts.FirstOrDefault(x =>
                    x.WarehouseId == _state.WarehouseRaw
                    && x.StorageLocationId == _state.LocationRaw
                    && (x.Lines ?? []).Any(line => line.ItemId == itemId
                        && line.StockStatus == "available"
                        && ParseQuantity(line.DifferenceQuantity.Value) == recipe.Difference));

                if (count is null)
                {
                    var projected = await AvailableAtRawAsync(itemId);

                    count = await _demo.PostAsync<CycleCount>(
                        "/api/v1/cycle-counts",
                        new
                        {
                            legalEntityId = _state.EntityOne,
                            warehouseId = _state.WarehouseRaw,
                            storageLocationId = _state.LocationRaw,
                            lines = new[]
                            {
                                new
                                {
                                    itemId,
                                    stockStatus = "available",
                                    countedQuantity = Quantity(projected + recipe.Difference, uom),
                                    lotId = (Guid?)null,
                                    serialId = (Guid?)null
                                }
                            }
                        },
                        $"demo:cycle-count:{recipe.Key}");
                    counts.Add(count);
                }

                if (!recipe.Post || count.Status is "closed" or "posted")
                {
                    continue;
                }

                await _demo.SendAsync(
                    HttpMethod.Post,
                    $"/api/v1/cycle-counts/{count.Id}/post",
                    new { },
                    $"demo:cycle-count-post:{recipe.Key}",
                    count.Version);
            }
        }

        private async Task<decimal> AvailableAtRawAsync(Guid itemId)
        {
            var balances = await _demo.GetAllAsync<StockBalance>(
                $"/api/v1/stock-balances?legalEntityId={_state.EntityOne}&itemId={itemId}");

            return balances
                .Where(x => x.WarehouseId == _state.WarehouseRaw
                    && x.StorageLocationId == _state.LocationRaw
                    && x.LotId is null
                    && x.SerialId is null
                    && string.Equals(x.StockStatus, "available", StringComparison.Ordinal))
                .Sum(x => ParseQuantity(x.Quantity.Value));
        }

        private async Task EnsureWorkCenterAsync(WorkCenterRecipe recipe)
        {
            var workCenters = await _demo.GetAllAsync<WorkCenter>($"/api/v1/work-centers?legalEntityId={_state.EntityOne}");
            var workCenter = workCenters.FirstOrDefault(x => x.Code == recipe.Code);

            if (workCenter is null)
            {
                workCenter = await _demo.PostAsync<WorkCenter>(
                    "/api/v1/work-centers",
                    new
                    {
                        legalEntityId = _state.EntityOne,
                        facilityId = _state.FacilityOne,
                        code = recipe.Code,
                        name = recipe.Name
                    });
            }

            _state.WorkCenters[recipe.Code] = workCenter.Id;

            var details = await _demo.GetAsync<WorkCenter>($"/api/v1/work-centers/{workCenter.Id}");

            if (details.Rates?.Any(x => x.EffectiveFrom == _monthStartOne) == true)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/work-centers/{workCenter.Id}/rates",
                new
                {
                    laborRatePerHour = Money(recipe.LaborRate, DemoRecipe.CurrencyOne),
                    machineRatePerHour = Money(recipe.MachineRate, DemoRecipe.CurrencyOne),
                    overheadPercentage = recipe.OverheadPercent.ToString("0.0000", CultureInfo.InvariantCulture),
                    effectiveFrom = _monthStartOne
                },
                null,
                details.Version);
        }

        private async Task EnsureDefinitionAsync(ProductionDefinitionRecipe recipe)
        {
            var definitions = await _demo.GetAllAsync<ProductionDefinition>($"/api/v1/production-definitions?legalEntityId={_state.EntityOne}");
            var definition = definitions.FirstOrDefault(x => x.Code == recipe.Code);

            if (definition is null)
            {
                definition = await _demo.PostAsync<ProductionDefinition>(
                    "/api/v1/production-definitions",
                    new
                    {
                        legalEntityId = _state.EntityOne,
                        itemId = RequireItem(recipe.ItemCode),
                        code = recipe.Code,
                        name = recipe.Name,
                        productionModel = "discrete",
                        facilityId = _state.FacilityOne
                    });
            }

            _state.Definitions[recipe.Code] = definition.Id;

            var details = await _demo.GetAsync<ProductionDefinition>($"/api/v1/production-definitions/{definition.Id}");
            var revision = details.Revisions?.FirstOrDefault(x => x.RevisionCode == "A");

            if (revision is null)
            {
                revision = await _demo.PostAsync<ProductionDefinitionRevision>(
                    $"/api/v1/production-definitions/{definition.Id}/revisions",
                    new
                    {
                        revisionCode = "A",
                        effectiveFrom = _monthStartOne,
                        lines = recipe.Inputs.Select(input => new
                        {
                            lineType = "input",
                            itemId = RequireItem(input.ItemCode),
                            quantity = Quantity(input.Quantity, RequireItemUom(input.ItemCode))
                        }),
                        operations = recipe.Operations.Select(operation => new
                        {
                            sequence = operation.Sequence,
                            workCenterId = _state.WorkCenters[operation.WorkCenterCode],
                            setupMinutes = operation.SetupMinutes,
                            runTimeMinutesPerUnit = operation.RunTimeMinutesPerUnit.ToString("0.0000", CultureInfo.InvariantCulture)
                        })
                    });
            }

            _state.Revisions[recipe.Code] = revision.Id;

            details = await _demo.GetAsync<ProductionDefinition>($"/api/v1/production-definitions/{definition.Id}");

            if (details.ActiveRevisionId == revision.Id)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/production-definitions/{definition.Id}/activate-revision",
                new { revisionId = revision.Id });
        }

        private async Task EnsureProductionOrderAsync(ProductionRecipe recipe)
        {
            var itemCode = DemoRecipe.Definitions.First(x => x.Code == recipe.DefinitionCode).ItemCode;
            var outputItemId = RequireItem(itemCode);
            var revisionId = _state.Revisions[recipe.DefinitionCode];
            var plannedStart = Clamp(_todayOne.AddDays(recipe.StartOffset));
            var plannedFinish = Clamp(_todayOne.AddDays(recipe.FinishOffset));

            var orders = await _demo.GetAllAsync<ProductionOrder>($"/api/v1/production-orders?legalEntityId={_state.EntityOne}");
            var order = orders.FirstOrDefault(x =>
                x.OutputItemId == outputItemId
                && ParseQuantity(x.PlannedQuantity.Value) == recipe.Quantity);

            if (order is null)
            {
                order = await _demo.PostAsync<ProductionOrder>(
                    "/api/v1/production-orders",
                    new
                    {
                        legalEntityId = _state.EntityOne,
                        facilityId = _state.FacilityOne,
                        outputItemId,
                        plannedQuantity = Quantity(recipe.Quantity, RequireItemUom(itemCode)),
                        productionModel = "discrete",
                        definitionRevisionIds = new
                        {
                            bomRevisionId = revisionId,
                            routingRevisionId = revisionId
                        },
                        plannedStart,
                        plannedFinish
                    });
            }

            await AdvanceProductionAsync(order, recipe, itemCode);
        }

        private async Task AdvanceProductionAsync(ProductionOrder order, ProductionRecipe recipe, string itemCode)
        {
            if (recipe.Stage == "draft")
            {
                return;
            }

            order = await _demo.GetAsync<ProductionOrder>($"/api/v1/production-orders/{order.Id}");

            if (recipe.Stage == "cancelled")
            {
                if (order.Status != "cancelled")
                {
                    await _approver.PostAsync<ProductionOrder>(
                        $"/api/v1/production-orders/{order.Id}/cancel",
                        new { reason = "The demo request was withdrawn." },
                        ifMatch: order.Version);
                }

                return;
            }

            if (order.Status == "draft")
            {
                order = await _demo.PostAsync<ProductionOrder>(
                    $"/api/v1/production-orders/{order.Id}/plan",
                    new { },
                    ifMatch: order.Version);
            }

            if (order.Status == "planned")
            {
                order = await _approver.PostAsync<ProductionOrder>(
                    $"/api/v1/production-orders/{order.Id}/release",
                    new { },
                    ifMatch: order.Version);
            }

            if (recipe.Stage == "released")
            {
                return;
            }

            await EnsureMaterialIssuedAsync(order);
            order = await _demo.GetAsync<ProductionOrder>($"/api/v1/production-orders/{order.Id}");

            if (recipe.Stage == "in_progress")
            {
                var operation = order.Operations?.OrderBy(x => x.Sequence).FirstOrDefault();

                if (operation is not null
                    && ParseQuantity(operation.CompletedQuantity.Value) + ParseQuantity(operation.RejectedQuantity.Value) <= 0m)
                {
                    var half = ParseQuantity(operation.PlannedQuantity.Value) / 2m;

                    await _demo.SendAsync(
                        HttpMethod.Post,
                        $"/api/v1/production-orders/{order.Id}/report",
                        new
                        {
                            reportedAt = ProductionReportAt(order),
                            operationSequence = operation.Sequence,
                            startedQuantity = Quantity(half, operation.PlannedQuantity.Uom),
                            completedQuantity = Quantity(half, operation.PlannedQuantity.Uom)
                        },
                        $"demo:operation:{order.Id}:{operation.Sequence}");
                }

                return;
            }

            foreach (var operation in order.Operations ?? [])
            {
                if (ParseQuantity(operation.CompletedQuantity.Value) + ParseQuantity(operation.RejectedQuantity.Value) > 0m)
                {
                    continue;
                }

                var planned = ParseQuantity(operation.PlannedQuantity.Value);

                await _demo.SendAsync(
                    HttpMethod.Post,
                    $"/api/v1/production-orders/{order.Id}/report",
                    new
                    {
                        reportedAt = ProductionReportAt(order),
                        operationSequence = operation.Sequence,
                        startedQuantity = Quantity(planned, operation.PlannedQuantity.Uom),
                        completedQuantity = Quantity(planned, operation.PlannedQuantity.Uom)
                    },
                    $"demo:operation:{order.Id}:{operation.Sequence}");
            }

            order = await _demo.GetAsync<ProductionOrder>($"/api/v1/production-orders/{order.Id}");

            if (ParseQuantity(order.OutputQuantity.Value) < ParseQuantity(order.PlannedQuantity.Value))
            {
                var remaining = ParseQuantity(order.PlannedQuantity.Value) - ParseQuantity(order.OutputQuantity.Value);
                var prefix = recipe.DefinitionCode == "DEF-BRK" ? "BRK" : "ENC";

                var report = await _demo.PostAsync<ProductionReport>(
                    $"/api/v1/production-orders/{order.Id}/report",
                    new
                    {
                        reportedAt = ProductionReportAt(order),
                        outputs = new[]
                        {
                            new
                            {
                                itemId = order.OutputItemId,
                                quantity = Quantity(remaining, order.PlannedQuantity.Uom),
                                warehouseId = _state.WarehouseFinished,
                                storageLocationId = _state.LocationFinished,
                                lotCode = DemoRecipe.LotCode(prefix, _todayOne.Year)
                            }
                        }
                    },
                    $"demo:output:{order.Id}");

                if (report.Outputs?.FirstOrDefault(x => x.LotId is not null)?.LotId is { } lotId)
                {
                    _state.Lots[itemCode] = lotId;
                }
            }

            order = await _demo.GetAsync<ProductionOrder>($"/api/v1/production-orders/{order.Id}");
            await EnsureInspectionReleasedAsync(order.Id, itemCode, "production_output", 0m);
            order = await _demo.GetAsync<ProductionOrder>($"/api/v1/production-orders/{order.Id}");

            if (order.Status == "in_progress")
            {
                order = await _approver.PostAsync<ProductionOrder>(
                    $"/api/v1/production-orders/{order.Id}/complete",
                    new { },
                    ifMatch: order.Version);
            }

            if (recipe.Stage == "closed" && order.Status == "completed")
            {
                await _approver.SendAsync(
                    HttpMethod.Post,
                    $"/api/v1/production-orders/{order.Id}/close",
                    new { },
                    $"demo:production-close:{order.Id}",
                    order.Version);
            }
        }

        private async Task EnsureMaterialIssuedAsync(ProductionOrder order)
        {
            var pending = (order.MaterialRequirements ?? [])
                .Where(x => ParseQuantity(x.RequiredQuantity.Value) - ParseQuantity(x.IssuedQuantity.Value) > 0m)
                .ToList();

            if (pending.Count == 0)
            {
                return;
            }

            var lines = new List<object>();

            foreach (var material in pending)
            {
                var remaining = ParseQuantity(material.RequiredQuantity.Value) - ParseQuantity(material.IssuedQuantity.Value);
                var itemCode = CodeOf(material.ItemId);
                var item = DemoRecipe.Items.First(x => x.Code == itemCode);
                var tracked = item.TrackingPolicy == "lot";

                if (tracked && !_state.Lots.ContainsKey(itemCode))
                {
                    throw new DemoException("GET", $"/api/v1/production-orders/{order.Id}", new DemoProblem("INVENTORY_LOT_MISSING", $"The lot for {itemCode} is missing.", 404));
                }

                var issueLot = tracked
                    ? await ResolveIssueLotAsync(order.LegalEntityId, itemCode, remaining, _state.Lots[itemCode])
                    : (Guid?)null;

                await EnsureRawStockAsync(
                    order.LegalEntityId,
                    itemCode,
                    item.Uom,
                    remaining,
                    issueLot);

                lines.Add(new
                {
                    materialLineId = material.Id,
                    quantity = Quantity(remaining, item.Uom),
                    warehouseId = _state.WarehouseRaw,
                    storageLocationId = _state.LocationRaw,
                    lotId = issueLot
                });
            }

            var issued = await _demo.PostAsync<ProductionReport>(
                $"/api/v1/production-orders/{order.Id}/material-issue",
                new { lines },
                $"demo:material:{order.Id}:{order.Version}",
                ifMatch: order.Version);
            var sequence = order.Operations?.OrderBy(x => x.Sequence).FirstOrDefault()?.Sequence ?? 1;
            var consumptions = (issued.Consumptions ?? [])
                .Select(line => new
                {
                    materialLineId = line.MaterialLineId,
                    itemId = line.ItemId,
                    operationSequence = sequence,
                    quantity = line.Quantity,
                    warehouseId = _state.WarehouseRaw,
                    storageLocationId = _state.LocationRaw,
                    lotId = line.LotId
                })
                .ToList();

            if (consumptions.Count > 0)
            {
                await _demo.SendAsync(
                    HttpMethod.Post,
                    $"/api/v1/production-orders/{order.Id}/report",
                    new { reportedAt = ProductionReportAt(order), consumptions },
                    $"demo:consumption:{order.Id}:{order.Version + 1}");
            }
        }

        private async Task<Guid> ResolveIssueLotAsync(
            Guid legalEntityId,
            string itemCode,
            decimal required,
            Guid preferredLotId)
        {
            var balances = await _demo.GetAllAsync<StockBalance>(
                $"/api/v1/stock-balances?legalEntityId={legalEntityId}&itemId={RequireItem(itemCode)}");

            var stocked = balances
                .Where(x => x.WarehouseId == _state.WarehouseRaw
                    && x.StorageLocationId == _state.LocationRaw
                    && string.Equals(x.StockStatus, "available", StringComparison.Ordinal)
                    && x.LotId is not null)
                .OrderByDescending(x => ParseQuantity(x.Quantity.Value))
                .ToList();

            if (stocked.FirstOrDefault(x => x.LotId == preferredLotId && ParseQuantity(x.Quantity.Value) >= required) is { } preferred)
            {
                return preferred.LotId!.Value;
            }

            return stocked.FirstOrDefault(x => ParseQuantity(x.Quantity.Value) >= required)?.LotId
                ?? preferredLotId;
        }

        private async Task EnsureRawStockAsync(
            Guid legalEntityId,
            string itemCode,
            string uom,
            decimal required,
            Guid? lotId)
        {
            var balances = await _demo.GetAllAsync<StockBalance>(
                $"/api/v1/stock-balances?legalEntityId={legalEntityId}&itemId={RequireItem(itemCode)}");

            var available = balances
                .Where(x => x.WarehouseId == _state.WarehouseRaw
                    && x.StorageLocationId == _state.LocationRaw
                    && string.Equals(x.StockStatus, "available", StringComparison.Ordinal)
                    && (lotId is null || x.LotId == lotId))
                .Sum(x => ParseQuantity(x.Quantity.Value));

            if (available >= required)
            {
                return;
            }

            var shortfall = required - available;
            var source = balances
                .Where(x => string.Equals(x.StockStatus, "available", StringComparison.Ordinal)
                    && (lotId is null || x.LotId == lotId)
                    && !(x.WarehouseId == _state.WarehouseRaw && x.StorageLocationId == _state.LocationRaw)
                    && ParseQuantity(x.Quantity.Value) >= shortfall)
                .OrderByDescending(x => ParseQuantity(x.Quantity.Value))
                .FirstOrDefault()
                ?? throw new DemoException(
                    "POST",
                    "/api/v1/stock-transfers",
                    new DemoProblem("DEMO_STOCK_UNAVAILABLE", $"No store holds {shortfall} {uom} of {itemCode} to restock the raw store.", 422));

            var transfer = await _demo.PostAsync<StockTransfer>(
                "/api/v1/stock-transfers",
                new
                {
                    legalEntityId,
                    itemId = RequireItem(itemCode),
                    lotId,
                    quantity = Quantity(shortfall, uom),
                    fromWarehouseId = source.WarehouseId,
                    fromStorageLocationId = source.StorageLocationId,
                    toWarehouseId = _state.WarehouseRaw,
                    toStorageLocationId = _state.LocationRaw
                },
                $"demo:transfer:{itemCode}:{required}:{available}");

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/stock-transfers/{transfer.Id}/receive",
                new { },
                $"demo:transfer-receive:{transfer.Id}",
                transfer.Version);
        }

        private async Task SeedSalesAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            await ResolveAvailableLotAsync("FG-BRK-200");
            await ResolveAvailableLotAsync("FG-ENC-6040");

            var quotationRecipe = DemoRecipe.Sales.First(x => x.Stage == "quotation");
            var quotation = await EnsureQuotationAsync(quotationRecipe);

            foreach (var recipe in DemoRecipe.Sales.Where(x => x.Stage != "quotation"))
            {
                await RunSalesOrderAsync(recipe, recipe.CustomerCode == quotationRecipe.CustomerCode ? quotation : null);
            }

            foreach (var recipe in DemoRecipe.DraftQuotations)
            {
                await EnsureDraftQuotationAsync(recipe);
            }
        }

        private async Task ResolveAvailableLotAsync(string itemCode)
        {
            var rows = await _demo.GetAllAsync<StockBalance>(
                $"/api/v1/stock-balances?legalEntityId={_state.EntityOne}&itemId={RequireItem(itemCode)}");

            var lotId = rows
                .Where(x => x.StockStatus == "available" && x.LotId is not null && ParseQuantity(x.Quantity.Value) > 0m)
                .OrderByDescending(x => ParseQuantity(x.Quantity.Value))
                .Select(x => x.LotId!.Value)
                .FirstOrDefault();

            if (lotId != Guid.Empty)
            {
                _state.Lots[itemCode] = lotId;
            }
        }

        private async Task<Quotation> EnsureQuotationAsync(SalesRecipe recipe)
        {
            var quotations = await _demo.GetAllAsync<Quotation>($"/api/v1/quotations?legalEntityId={_state.EntityOne}");
            var quotation = quotations.FirstOrDefault(x =>
                x.CustomerId == RequirePartner(recipe.CustomerCode) && x.QuotationDate == _todayOne);

            if (quotation is null)
            {
                quotation = await _demo.PostAsync<Quotation>(
                    "/api/v1/quotations",
                    new
                    {
                        legalEntityId = _state.EntityOne,
                        customerId = RequirePartner(recipe.CustomerCode),
                        quotationDate = _todayOne,
                        requestedDeliveryDate = Clamp(_todayOne.AddDays(recipe.RequestedOffset)),
                        lines = new[]
                        {
                            new
                            {
                                itemId = RequireItem(recipe.ItemCode),
                                quantity = Quantity(recipe.Quantity, RequireItemUom(recipe.ItemCode)),
                                uom = RequireItemUom(recipe.ItemCode),
                                unitPrice = Money(recipe.UnitPrice, DemoRecipe.CurrencyOne)
                            }
                        }
                    });
            }

            if (quotation.Status == "accepted")
            {
                return quotation;
            }

            if (quotation.Status == "draft")
            {
                quotation = await _demo.PostAsync<Quotation>(
                    $"/api/v1/quotations/{quotation.Id}/issue",
                    new { },
                    ifMatch: quotation.Version);
            }

            return await _demo.PostAsync<Quotation>(
                $"/api/v1/quotations/{quotation.Id}/accept",
                new { },
                ifMatch: quotation.Version);
        }

        private async Task EnsureDraftQuotationAsync(DraftQuotationRecipe recipe)
        {
            var legalEntityId = recipe.Entity == 2 ? _state.EntityTwo : _state.EntityOne;
            var currency = recipe.Entity == 2 ? DemoRecipe.CurrencyTwo : DemoRecipe.CurrencyOne;
            var today = TodayFor(legalEntityId);
            var customerId = RequirePartner(recipe.CustomerCode);
            var quotations = await _demo.GetAllAsync<Quotation>($"/api/v1/quotations?legalEntityId={legalEntityId}");

            if (quotations.Any(x => x.LegalEntityId == legalEntityId && x.CustomerId == customerId && x.Status == "draft"))
            {
                return;
            }

            await _demo.PostAsync<Quotation>(
                "/api/v1/quotations",
                new
                {
                    legalEntityId,
                    customerId,
                    quotationDate = today,
                    requestedDeliveryDate = Clamp(today.AddDays(recipe.RequestedOffset)),
                    lines = new[]
                    {
                        new
                        {
                            itemId = RequireItem(recipe.ItemCode),
                            quantity = Quantity(recipe.Quantity, RequireItemUom(recipe.ItemCode)),
                            uom = RequireItemUom(recipe.ItemCode),
                            unitPrice = Money(recipe.UnitPrice, currency)
                        }
                    }
                });
        }

        private async Task RunSalesOrderAsync(SalesRecipe recipe, Quotation? quotation)
        {
            var legalEntityId = recipe.Entity == 2 ? _state.EntityTwo : _state.EntityOne;
            var currency = recipe.Entity == 2 ? DemoRecipe.CurrencyTwo : DemoRecipe.CurrencyOne;
            var warehouseId = recipe.Entity == 2 ? _state.WarehouseTwo : _state.WarehouseFinished;
            var locationId = recipe.Entity == 2 ? _state.LocationTwo : _state.LocationFinished;
            var today = recipe.Entity == 2 ? _todayTwo : _todayOne;
            var requestedDate = Clamp(today.AddDays(recipe.RequestedOffset));
            var itemId = RequireItem(recipe.ItemCode);

            var orders = await _demo.GetAllAsync<SalesOrder>($"/api/v1/sales-orders?legalEntityId={legalEntityId}");
            var order = orders.FirstOrDefault(x =>
                x.CustomerId == RequirePartner(recipe.CustomerCode)
                && x.RequestedDeliveryDate == requestedDate
                && (x.Lines ?? []).Any(line => line.ItemId == itemId && ParseQuantity(line.OrderedQuantity.Value) == recipe.Quantity));

            if (order is null)
            {
                order = await _demo.PostAsync<SalesOrder>(
                    "/api/v1/sales-orders",
                    new
                    {
                        legalEntityId,
                        customerId = RequirePartner(recipe.CustomerCode),
                        sourceQuotationId = recipe.Stage == "reserved" ? quotation?.Id : (Guid?)null,
                        orderDate = today,
                        requestedDeliveryDate = requestedDate,
                        lines = new[]
                        {
                            new
                            {
                                itemId,
                                quantity = Quantity(recipe.Quantity, RequireItemUom(recipe.ItemCode)),
                                uom = RequireItemUom(recipe.ItemCode),
                                warehouseId,
                                storageLocationId = locationId,
                                lotId = _state.Lots.TryGetValue(recipe.ItemCode, out var orderLotId) ? orderLotId : (Guid?)null,
                                requiredDate = requestedDate,
                                unitPrice = Money(recipe.UnitPrice, currency)
                            }
                        }
                    });
            }

            switch (recipe.Stage)
            {
                case "confirmed":
                    await ConfirmSalesOrderAsync(order);
                    break;
                case "reserved":
                    order = await ConfirmSalesOrderAsync(order);
                    await ReserveSalesOrderAsync(order);
                    break;
                case "shipping":
                    order = await ConfirmSalesOrderAsync(order);
                    order = await ReserveSalesOrderAsync(order);
                    await EnsureDeliveryAsync(order, confirm: false);
                    break;
                case "delivered":
                case "invoiced":
                    order = await ConfirmSalesOrderAsync(order);
                    order = await ReserveSalesOrderAsync(order);
                    var delivery = await EnsureDeliveryAsync(order, confirm: true);

                    if (delivery is not null)
                    {
                        await SettleCustomerInvoiceAsync(delivery, recipe);
                    }

                    break;
                case "cancelled":
                    await CancelSalesOrderAsync(order);
                    break;
            }
        }

        private async Task<SalesOrder> ConfirmSalesOrderAsync(SalesOrder order)
        {
            order = await _demo.GetAsync<SalesOrder>($"/api/v1/sales-orders/{order.Id}");

            if (order.Status != "draft")
            {
                return order;
            }

            return await _demo.PostAsync<SalesOrder>(
                $"/api/v1/sales-orders/{order.Id}/confirm",
                new { },
                ifMatch: order.Version);
        }

        private async Task<SalesOrder> ReserveSalesOrderAsync(SalesOrder order)
        {
            order = await _demo.GetAsync<SalesOrder>($"/api/v1/sales-orders/{order.Id}");

            if (order.Status is not ("confirmed" or "partially_reserved"))
            {
                return order;
            }

            var lines = (order.Lines ?? [])
                .Where(x => ParseQuantity(x.OrderedQuantity.Value) - ParseQuantity(x.ReservedQuantity.Value) - ParseQuantity(x.DeliveredQuantity.Value) > 0m)
                .Select(x => new
                {
                    salesOrderLineId = x.Id,
                    storageLocationId = x.StorageLocationId,
                    lotId = x.LotId ?? (_state.Lots.TryGetValue(CodeOf(x.ItemId), out var reserveLotId) ? reserveLotId : (Guid?)null)
                })
                .ToList();

            return await _demo.PostAsync<SalesOrder>(
                $"/api/v1/sales-orders/{order.Id}/reserve",
                new { lines },
                ifMatch: order.Version);
        }

        private async Task<DeliveryRequest?> EnsureDeliveryAsync(SalesOrder order, bool confirm)
        {
            order = await _demo.GetAsync<SalesOrder>($"/api/v1/sales-orders/{order.Id}");

            if (order.Status is not ("reserved" or "partially_reserved" or "partially_delivered"))
            {
                return null;
            }

            var deliveries = await _demo.GetAllAsync<DeliveryRequest>($"/api/v1/delivery-requests?salesOrderId={order.Id}");

            if (deliveries.FirstOrDefault() is { } existing)
            {
                return confirm && existing.Status == "open" ? await ConfirmDeliveryAsync(existing) : existing;
            }

            var line = order.Lines![0];
            var quantity = ParseQuantity(line.ReservedQuantity.Value) > 0m
                ? ParseQuantity(line.ReservedQuantity.Value)
                : ParseQuantity(line.OrderedQuantity.Value);

            var itemCode = CodeOf(line.ItemId);

            var delivery = await _demo.PostAsync<DeliveryRequest>(
                "/api/v1/delivery-requests",
                new
                {
                    salesOrderId = order.Id,
                    warehouseId = line.WarehouseId,
                    shipDate = _todayOne,
                    lines = new[]
                    {
                        new
                        {
                            salesOrderLineId = line.Id,
                            quantity = Quantity(quantity, line.Uom),
                            lotId = _state.Lots.TryGetValue(itemCode, out var lotId) ? lotId : (Guid?)null,
                            storageLocationId = line.StorageLocationId
                        }
                    }
                });

            return confirm ? await ConfirmDeliveryAsync(delivery) : delivery;
        }

        private Task<DeliveryRequest> ConfirmDeliveryAsync(DeliveryRequest delivery) =>
            delivery.Status == "confirmed"
                ? Task.FromResult(delivery)
                : _demo.PostAsync<DeliveryRequest>(
                    $"/api/v1/delivery-requests/{delivery.Id}/confirm",
                    new { },
                    $"demo:delivery:{delivery.Id}",
                    delivery.Version);

        private async Task SettleCustomerInvoiceAsync(DeliveryRequest delivery, SalesRecipe recipe)
        {
            if (string.IsNullOrEmpty(delivery.InvoiceNumber))
            {
                return;
            }

            var invoices = await _demo.GetAllAsync<CustomerInvoice>(
                $"/api/v1/customer-invoices?legalEntityId={_state.EntityOne}&customerId={RequirePartner(recipe.CustomerCode)}");

            var invoice = invoices.FirstOrDefault(x => x.DocumentNumber == delivery.InvoiceNumber);

            if (invoice is null)
            {
                return;
            }

            var outstanding = ParseQuantity(invoice.OutstandingAmount.Amount);

            if (outstanding <= 0m)
            {
                return;
            }

            var amount = recipe.Stage == "invoiced"
                ? Math.Min(DemoRecipe.PartialCustomerReceipt, outstanding)
                : outstanding;

            var receipt = await _demo.PostAsync<CustomerReceipt>(
                "/api/v1/customer-receipts",
                new
                {
                    customerId = invoice.CustomerId,
                    legalEntityId = _state.EntityOne,
                    bankAccountCode = DemoRecipe.BankAccountCode,
                    valueDate = _todayOne,
                    currency = invoice.OutstandingAmount.Currency,
                    amount = Money(amount, invoice.OutstandingAmount.Currency),
                    allocations = new[]
                    {
                        new
                        {
                            customerInvoiceId = invoice.Id,
                            amount = Money(amount, invoice.OutstandingAmount.Currency)
                        }
                    }
                },
                $"demo:customer-receipt:{invoice.Id}");

            if (receipt.Status == "posted")
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/customer-receipts/{receipt.Id}/post",
                new { },
                $"demo:customer-receipt-post:{receipt.Id}",
                receipt.Version);
        }

        private async Task CancelSalesOrderAsync(SalesOrder order)
        {
            order = await _demo.GetAsync<SalesOrder>($"/api/v1/sales-orders/{order.Id}");

            if (order.Status == "cancelled")
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/sales-orders/{order.Id}/cancel",
                new { reason = "Customer withdrew the request." },
                ifMatch: order.Version);
        }

        private async Task SeedAccountingAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            await EnsureSalesReturnsAsync();
            await EnsureCreditNoteAsync();

            var recipe = DemoRecipe.BankStatement;
            var statements = await _demo.GetAllAsync<BankStatement>($"/api/v1/bank-statements?legalEntityId={_state.EntityOne}");
            var statement = statements.FirstOrDefault(x =>
                x.BankAccountCode == DemoRecipe.BankAccountCode
                && ParseQuantity(x.OpeningBalance.Amount) == recipe.OpeningBalance);

            if (statement is null)
            {
                var receipts = await _demo.GetAllAsync<CustomerReceipt>($"/api/v1/customer-receipts?legalEntityId={_state.EntityOne}");
                var payments = await _demo.GetAllAsync<SupplierPayment>($"/api/v1/supplier-payments?legalEntityId={_state.EntityOne}");

                var lines = recipe.Lines
                    .Where(line => line.Direction == "in"
                        ? receipts.Any(x => IsSettled(x.Status, x.BankAccountCode, x.Currency, ParseQuantity(x.ReceivedAmount.Amount), line.Amount))
                        : payments.Any(x => IsSettled(x.Status, x.BankAccountCode, x.Currency, ParseQuantity(x.PaidAmount.Amount), line.Amount)))
                    .ToList();

                var closing = lines.Sum(line => line.Direction == "in" ? line.Amount : -line.Amount);

                statement = await _demo.PostAsync<BankStatement>(
                    "/api/v1/bank-statements",
                    new
                    {
                        legalEntityId = _state.EntityOne,
                        bankAccountCode = DemoRecipe.BankAccountCode,
                        currency = DemoRecipe.CurrencyOne,
                        openingBalance = Money(recipe.OpeningBalance, DemoRecipe.CurrencyOne),
                        closingBalance = Money(closing, DemoRecipe.CurrencyOne),
                        lines = lines.Select(line => new
                        {
                            valueDate = _todayOne,
                            amount = Money(line.Amount, DemoRecipe.CurrencyOne),
                            direction = line.Direction,
                            reference = line.Reference
                        })
                    });
            }

            if (statement.Status == "closed")
            {
                return;
            }

            statement = await _demo.PostAsync<BankStatement>(
                $"/api/v1/bank-statements/{statement.Id}/match",
                new { },
                ifMatch: statement.Version);

            if (statement.UnmatchedLineCount > 0)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/bank-statements/{statement.Id}/close",
                new { },
                ifMatch: statement.Version);
        }

        private async Task EnsureSalesReturnsAsync()
        {
            var orders = await _demo.GetAllAsync<SalesOrder>($"/api/v1/sales-orders?legalEntityId={_state.EntityOne}");
            var returns = (await _demo.GetAllAsync<SalesReturn>($"/api/v1/sales-returns?legalEntityId={_state.EntityOne}")).ToList();

            foreach (var recipe in DemoRecipe.SalesReturns)
            {
                var customerId = RequirePartner(recipe.CustomerCode);

                foreach (var order in orders.Where(x => x.CustomerId == customerId))
                {
                    var deliveries = await _demo.GetAllAsync<DeliveryRequest>($"/api/v1/delivery-requests?salesOrderId={order.Id}");
                    var delivery = deliveries.FirstOrDefault(x =>
                        x.Status == "confirmed" && !string.IsNullOrEmpty(x.InvoiceNumber));

                    if (delivery?.Lines is not { Count: > 0 })
                    {
                        continue;
                    }

                    var salesReturn = returns.FirstOrDefault(x => x.DeliveryRequestId == delivery.Id);

                    if (salesReturn is null)
                    {
                        var line = delivery.Lines[0];
                        salesReturn = await _demo.PostAsync<SalesReturn>(
                            "/api/v1/sales-returns",
                            new
                            {
                                salesOrderId = delivery.SalesOrderId,
                                deliveryRequestId = delivery.Id,
                                reason = recipe.Reason,
                                lines = new[]
                                {
                                    new
                                    {
                                        salesOrderLineId = line.SalesOrderLineId,
                                        itemId = line.ItemId,
                                        quantity = Quantity(recipe.Quantity, RequireItemUom(line.ItemId)),
                                        uom = RequireItemUom(line.ItemId),
                                        lotId = line.LotId,
                                        deliveryRequestLineId = line.Id,
                                        storageLocationId = line.StorageLocationId
                                    }
                                }
                            },
                            $"demo:sales-return:{delivery.Id}");
                        returns.Add(salesReturn);
                    }

                    if (recipe.Authorize && salesReturn.Status != "authorized")
                    {
                        await _demo.SendAsync(
                            HttpMethod.Post,
                            $"/api/v1/sales-returns/{salesReturn.Id}/authorize",
                            new { },
                            ifMatch: salesReturn.Version);
                    }

                    break;
                }
            }
        }

        private async Task EnsureCreditNoteAsync()
        {
            var recipe = DemoRecipe.CreditNote;
            var customerId = RequirePartner(recipe.CustomerCode);
            var invoices = await _demo.GetAllAsync<CustomerInvoice>(
                $"/api/v1/customer-invoices?legalEntityId={_state.EntityOne}&customerId={customerId}");
            var invoice = invoices.FirstOrDefault(x => x.Status is "posted" or "partially_paid");

            if (invoice is null)
            {
                return;
            }

            var notes = await _demo.GetAllAsync<CustomerCreditNote>(
                $"/api/v1/customer-credit-notes?legalEntityId={_state.EntityOne}");

            if (notes.Any(x => x.CorrectsInvoiceId == invoice.Id && x.Reason == recipe.Reason))
            {
                return;
            }

            var itemId = RequireItem(recipe.ItemCode);

            await _demo.SendAsync(
                HttpMethod.Post,
                "/api/v1/customer-credit-notes",
                new
                {
                    customerId,
                    legalEntityId = _state.EntityOne,
                    correctsInvoiceId = invoice.Id,
                    creditDate = _todayOne,
                    currency = DemoRecipe.CurrencyOne,
                    reason = recipe.Reason,
                    lines = new[]
                    {
                        new
                        {
                            itemId,
                            quantity = recipe.Quantity,
                            uom = RequireItemUom(recipe.ItemCode),
                            unitPrice = Money(recipe.UnitPrice, DemoRecipe.CurrencyOne),
                            taxCode = TaxCodeFor(itemId, _state.EntityOne),
                            description = recipe.Description
                        }
                    }
                },
                $"demo:credit-note:{invoice.Id}");
        }

        private async Task SeedQualityAsync()
        {
            if (_state.EntityOne == Guid.Empty)
            {
                return;
            }

            var failedDisposals = new List<Inspection>();

            foreach (var recipe in DemoRecipe.Purchases.Where(x => x.QualityOutcome is "failed_hold" or "failed_dispose"))
            {
                var inspection = await FindPurchaseInspectionAsync(recipe.RequisitionKey);

                if (inspection is null)
                {
                    continue;
                }

                inspection = await EnsureFailedInspectionAsync(inspection, recipe.ItemCode);

                if (recipe.QualityOutcome == "failed_dispose")
                {
                    failedDisposals.Add(inspection);
                }
            }

            var allNonconformances = await _demo.GetAllAsync<Nonconformance>(
                $"/api/v1/nonconformances?legalEntityId={_state.EntityOne}");
            var allActions = await _demo.GetAllAsync<CorrectiveAction>(
                $"/api/v1/corrective-actions?legalEntityId={_state.EntityOne}");

            foreach (var recipe in DemoRecipe.CorrectiveActions)
            {
                var inspection = await FindPurchaseInspectionAsync(recipe.Key);

                if (inspection is null)
                {
                    continue;
                }

                var nonconformance = allNonconformances.FirstOrDefault(x => x.InspectionId == inspection.Id);

                if (nonconformance is null)
                {
                    continue;
                }

                var action = allActions.FirstOrDefault(x =>
                    x.NonconformanceIds?.Contains(nonconformance.Id) == true);

                if (action is null)
                {
                    action = await _demo.PostAsync<CorrectiveAction>(
                        "/api/v1/corrective-actions",
                        new
                        {
                            legalEntityId = _state.EntityOne,
                            ownerId = _state.DemoUserId != Guid.Empty ? _state.DemoUserId : _state.ApproverUserId,
                            dueDate = _todayOne.AddDays(14),
                            rootCause = recipe.RootCause,
                            actionTaken = recipe.ActionTaken,
                            nonconformanceIds = new[] { nonconformance.Id }
                        });
                }

                if (!recipe.Close || action.Status != "open")
                {
                    continue;
                }

                await _demo.SendAsync(
                    HttpMethod.Post,
                    $"/api/v1/corrective-actions/{action.Id}/close",
                    new { verificationNote = recipe.VerificationNote },
                    ifMatch: action.Version);
            }

            foreach (var inspection in failedDisposals)
            {
                await DisposeFailedInspectionAsync(inspection);
            }

            var inspections = await _demo.GetAllAsync<Inspection>(
                $"/api/v1/inspections?legalEntityId={_state.EntityOne}");

            foreach (var scenario in DemoRecipe.InspectionScenarios)
            {
                await ResolveAvailableLotAsync(scenario.ItemCode);
                var inspection = inspections.FirstOrDefault(x =>
                    string.Equals(x.SourceEventId, scenario.Key, StringComparison.Ordinal));

                if (inspection is null)
                {
                    inspection = await _demo.PostAsync<Inspection>(
                        "/api/v1/inspections",
                        new
                        {
                            itemId = RequireItem(scenario.ItemCode),
                            legalEntityId = _state.EntityOne,
                            sourceType = scenario.SourceType,
                            sourceEventId = scenario.Key,
                            sourceDocumentId = (Guid?)Guid.NewGuid(),
                            lotId = _state.Lots.TryGetValue(scenario.ItemCode, out var lotId) ? lotId : (Guid?)null,
                            quantity = Quantity(scenario.Quantity, scenario.Uom)
                        });
                }

                if (scenario.CharacteristicCode is null || inspection.Status is "passed" or "failed")
                {
                    continue;
                }

                if (inspection.Results?.Any(x =>
                    string.Equals(x.CharacteristicCode, scenario.CharacteristicCode, StringComparison.OrdinalIgnoreCase)) == true)
                {
                    continue;
                }

                var characteristic = DemoRecipe.QualityPlans
                    .FirstOrDefault(x => x.ItemCode == scenario.ItemCode && x.SourceType == scenario.SourceType)?
                    .Characteristics.FirstOrDefault(x =>
                        string.Equals(x.Code, scenario.CharacteristicCode, StringComparison.OrdinalIgnoreCase));

                if (characteristic is null)
                {
                    continue;
                }

                await _demo.SendAsync(
                    HttpMethod.Post,
                    $"/api/v1/inspections/{inspection.Id}/results",
                    new
                    {
                        characteristicCode = characteristic.Code,
                        measuredValue = scenario.MeasuredValue,
                        uom = characteristic.Uom,
                        passed = true
                    },
                    ifMatch: inspection.Version);
            }
        }

        private async Task<Inspection?> FindPurchaseInspectionAsync(string requisitionKey)
        {
            var requisitions = await _demo.GetAllAsync<PurchaseRequisition>(
                $"/api/v1/purchase-requisitions?legalEntityId={_state.EntityOne}");
            var requisition = requisitions.FirstOrDefault(x => x.PeggedDemandRef == requisitionKey);

            if (requisition is null)
            {
                return null;
            }

            var orders = await _demo.GetAllAsync<PurchaseOrder>(
                $"/api/v1/purchase-orders?legalEntityId={_state.EntityOne}");
            var order = orders.FirstOrDefault(x => x.Source?.DocumentId == requisition.Id);

            if (order is null)
            {
                return null;
            }

            var receipts = await _demo.GetAllAsync<GoodsReceipt>(
                $"/api/v1/goods-receipts?purchaseOrderId={order.Id}");
            var receipt = receipts.FirstOrDefault();

            if (receipt is null)
            {
                return null;
            }

            var inspections = await _demo.GetAllAsync<Inspection>(
                $"/api/v1/inspections?sourceDocumentId={receipt.Id}");
            return inspections.FirstOrDefault();
        }

        private async Task<Inspection> EnsureFailedInspectionAsync(Inspection inspection, string itemCode)
        {
            if (inspection.Status is "failed" or "passed")
            {
                return inspection;
            }

            var plan = DemoRecipe.QualityPlans.FirstOrDefault(x =>
                x.ItemCode == itemCode && x.SourceType == "goods_receipt");
            var characteristic = plan?.Characteristics.FirstOrDefault();

            if (characteristic is null)
            {
                return inspection;
            }

            if (inspection.Results?.Any(x =>
                string.Equals(x.CharacteristicCode, characteristic.Code, StringComparison.OrdinalIgnoreCase)) == true)
            {
                return await _demo.GetAsync<Inspection>($"/api/v1/inspections/{inspection.Id}");
            }

            var measured = ParseQuantity(characteristic.UpperLimit) + 1m;
            var formatted = measured.ToString(
                $"F{characteristic.Precision}",
                CultureInfo.InvariantCulture);

            return await _demo.PostAsync<Inspection>(
                $"/api/v1/inspections/{inspection.Id}/results",
                new
                {
                    characteristicCode = characteristic.Code,
                    measuredValue = formatted,
                    uom = characteristic.Uom,
                    passed = false
                },
                ifMatch: inspection.Version);
        }

        private async Task DisposeFailedInspectionAsync(Inspection inspection)
        {
            var nonconformances = await _demo.GetAllAsync<Nonconformance>(
                $"/api/v1/nonconformances?legalEntityId={_state.EntityOne}");
            var nonconformance = nonconformances.FirstOrDefault(x => x.InspectionId == inspection.Id);

            if (nonconformance is null || nonconformance.Status != "open")
            {
                return;
            }

            var remaining = ParseQuantity(nonconformance.RemainingQuantity.Value);

            if (remaining <= 0m)
            {
                return;
            }

            await _demo.SendAsync(
                HttpMethod.Post,
                $"/api/v1/nonconformances/{nonconformance.Id}/dispositions",
                new
                {
                    decision = "scrap",
                    quantity = Quantity(remaining, nonconformance.RemainingQuantity.Uom),
                    appliesToStockStatus = "scrap",
                    inspectionId = inspection.Id
                },
                $"demo:qa-dispose:{nonconformance.Id}",
                nonconformance.Version);
        }

        private async Task LogCompletionAsync()
        {
            if (_state.TenantId == Guid.Empty)
            {
                return;
            }

            try
            {
                var items = (await _demo.GetAllAsync<Item>("/api/v1/items")).Count;
                var salesOrders = (await _demo.GetAllAsync<SalesOrder>($"/api/v1/sales-orders?legalEntityId={_state.EntityOne}")).Count;
                var purchaseOrders = (await _demo.GetAllAsync<PurchaseOrder>($"/api/v1/purchase-orders?legalEntityId={_state.EntityOne}")).Count;
                var productionOrders = (await _demo.GetAllAsync<ProductionOrder>($"/api/v1/production-orders?legalEntityId={_state.EntityOne}")).Count;

                _logger.LogInformation(
                    "Demo workspace ready: tenant {TenantId}, demo {DemoEmail}, approver {ApproverEmail}, {Items} items, {SalesOrders} sales orders, {PurchaseOrders} purchase orders, {ProductionOrders} production orders.",
                    _state.TenantId,
                    _options.DemoEmail,
                    _options.ApproverEmail,
                    items,
                    salesOrders,
                    purchaseOrders,
                    productionOrders);
            }
            catch (DemoException exception)
            {
                _logger.LogError(
                    "Demo seed phase {Phase} failed at {Method} {Path}: {Code} {Detail}",
                    "summary",
                    exception.Method,
                    exception.Path,
                    exception.Problem.Code,
                    exception.Problem.Detail);
            }
        }

        private async Task RunPhaseAsync(string name, Func<Task> phase)
        {
            try
            {
                await phase();
            }
            catch (DemoException exception)
            {
                _logger.LogError(
                    "Demo seed phase {Phase} failed at {Method} {Path}: {Code} {Detail}",
                    name,
                    exception.Method,
                    exception.Path,
                    exception.Problem.Code,
                    exception.Problem.Detail);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Demo seed phase {Phase} failed: {Message}", name, exception.Message);
            }
        }

        private Guid RequireItem(string code) =>
            _state.Items.TryGetValue(code, out var id)
                ? id
                : throw new DemoException("GET", "/api/v1/items", new DemoProblem("PLATFORM_RESOURCE_NOT_FOUND", $"The demo item {code} is missing.", 404));

        private string RequireItemUom(string code) =>
            DemoRecipe.Items.FirstOrDefault(x => x.Code == code)?.Uom
                ?? throw new DemoException("GET", "/api/v1/items", new DemoProblem("PLATFORM_RESOURCE_NOT_FOUND", $"The demo item {code} is missing.", 404));

        private string RequireItemUom(Guid itemId) => RequireItemUom(CodeOf(itemId));

        private string CodeOf(Guid itemId)
        {
            foreach (var entry in _state.Items)
            {
                if (entry.Value == itemId)
                {
                    return entry.Key;
                }
            }

            throw new DemoException("GET", "/api/v1/items", new DemoProblem("PLATFORM_RESOURCE_NOT_FOUND", $"The demo item {itemId} is missing.", 404));
        }

        private Guid RequirePartner(string code) =>
            _state.Partners.TryGetValue(code, out var id)
                ? id
                : throw new DemoException("GET", "/api/v1/business-partners", new DemoProblem("PLATFORM_RESOURCE_NOT_FOUND", $"The demo partner {code} is missing.", 404));

        private Guid RequireDepartment(string entityKey, string code)
        {
            if (_state.Departments.TryGetValue($"{entityKey}:{code}", out var id))
            {
                return id;
            }

            if (_state.Departments.TryGetValue($"{entityKey}:PROD", out var fallback))
            {
                return fallback;
            }

            throw new DemoException("GET", "/api/v1/departments", new DemoProblem("PLATFORM_RESOURCE_NOT_FOUND", $"The demo department {code} is missing.", 404));
        }

        private string TaxCodeFor(Guid itemId, Guid legalEntityId)
        {
            var code = CodeOf(itemId);
            var settings = legalEntityId == _state.EntityTwo ? DemoRecipe.SettingsTwo : DemoRecipe.SettingsOne;

            return settings.FirstOrDefault(x => x.ItemCode == code)?.TaxCode
                ?? throw new DemoException("GET", "/api/v1/items", new DemoProblem("MASTERDATA_ITEM_SETTINGS_MISSING", "The item settings are missing.", 404));
        }

        private static bool IsSettled(string status, string bankAccountCode, string currency, decimal amount, decimal expected) =>
            status == "posted"
            && bankAccountCode == DemoRecipe.BankAccountCode
            && currency == DemoRecipe.CurrencyOne
            && amount == expected;

        private DateOnly TodayFor(Guid legalEntityId) => legalEntityId == _state.EntityTwo ? _todayTwo : _todayOne;

        private DateOnly Clamp(DateOnly value) => value < _monthStartOne ? _monthStartOne : value;

        private DateTimeOffset ProductionReportAt(ProductionOrder order)
        {
            var date = _todayOne < order.PlannedStart
                ? order.PlannedStart
                : _todayOne > order.PlannedFinish
                    ? order.PlannedFinish
                    : _todayOne;

            return new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        }

        private static object Quantity(decimal value, string uom) => new
        {
            value = value.ToString("0.000000", CultureInfo.InvariantCulture),
            uom
        };

        private static object Money(decimal value, string currency) => new
        {
            amount = value.ToString("0.0000", CultureInfo.InvariantCulture),
            currency
        };

        private static decimal ParseQuantity(string value) =>
            decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

        private static DateOnly Today(string timeZone)
        {
            var zone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found)
                ? found
                : TimeZoneInfo.CreateCustomTimeZone(
                    $"demo-{timeZone.Replace('/', '-')}",
                    timeZone == "Asia/Singapore" ? TimeSpan.FromHours(8) : TimeSpan.FromHours(7),
                    timeZone,
                    timeZone);

            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        }

        private sealed class DemoState
        {
            public Guid TenantId { get; set; }

            public Guid OrganizationId { get; set; }

            public Guid DemoUserId { get; set; }

            public Guid ApproverUserId { get; set; }

            public Guid EntityOne { get; set; }

            public Guid EntityTwo { get; set; }

            public Guid FacilityOne { get; set; }

            public Guid FacilityTwo { get; set; }

            public Guid WarehouseRaw { get; set; }

            public Guid LocationRaw { get; set; }

            public Guid WarehouseFinished { get; set; }

            public Guid LocationFinished { get; set; }

            public Guid WarehouseTwo { get; set; }

            public Guid LocationTwo { get; set; }

            public Dictionary<string, Guid> Departments { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, Guid> Items { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, Guid> Partners { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, Guid> Lots { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, Guid> WorkCenters { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, Guid> Definitions { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, Guid> Revisions { get; } = new(StringComparer.Ordinal);
        }
    }
}
