using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal static class PartnerProfileWrite
{
    internal static Guid ResolveLegalEntity(Guid? queryValue, Guid? bodyValue)
    {
        if (queryValue is { } query
            && bodyValue is { } body
            && query != body)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The legal entity in the query and the body disagree.",
                new Dictionary<string, string> { ["legalEntityId"] = "Use the same legal entity in both places." });
        }

        var entityId = queryValue ?? bodyValue ?? Guid.Empty;

        if (entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "A legal entity is required for a commercial profile.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        return entityId;
    }

    internal static async Task<PaymentTerm?> ResolvePaymentTerm(
        MasterDataDbContext database,
        Guid tenantId,
        Guid? paymentTermId,
        string? paymentTermCode,
        CancellationToken cancellationToken)
    {
        PaymentTerm? term = null;

        if (paymentTermId is { } id)
        {
            term = await database.PaymentTerms
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.MASTERDATA_PAYMENT_TERM_UNKNOWN,
                    "The payment terms do not exist as active entries in the tenant catalog.",
                    new Dictionary<string, string> { ["paymentTermId"] = id.ToString() });
        }

        if (!string.IsNullOrWhiteSpace(paymentTermCode))
        {
            var code = MasterDataSupport.Code(paymentTermCode, "paymentTermCode");

            var byCode = await database.PaymentTerms
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Code == code && x.IsActive, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.MASTERDATA_PAYMENT_TERM_UNKNOWN,
                    "The payment terms do not exist as active entries in the tenant catalog.",
                    new Dictionary<string, string> { ["paymentTermCode"] = code });

            if (term is not null && term.Id != byCode.Id)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_VALUE_INVALID,
                    "The payment term id and code refer to different terms.",
                    new Dictionary<string, string> { ["paymentTermCode"] = code });
            }

            term = byCode;
        }

        return term;
    }

    internal static async Task<string?> ResolveCurrency(
        MasterDataDbContext database,
        Guid tenantId,
        string? value,
        string field,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return await CurrencyCatalog.RequireActiveAsync(database, tenantId, value, field, cancellationToken);
    }

    internal static void RequirePartnerActive(BusinessPartner partner)
    {
        if (!partner.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_INACTIVE,
                $"The business partner {partner.Code} is inactive.",
                new Dictionary<string, string> { ["partnerId"] = partner.Id.ToString() });
        }
    }

    internal static async Task<TaxRegistration?> ResolveTaxRegistration(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        string legalEntityCountryCode,
        Guid? taxRegistrationId,
        CancellationToken cancellationToken)
    {
        if (taxRegistrationId is not { } id)
        {
            return null;
        }

        var registration = await database.TaxRegistrations
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);

        if (registration is null
            || registration.PartnerId != partnerId
            || !registration.IsActive
            || !string.Equals(registration.CountryCode, legalEntityCountryCode, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TAX_REGISTRATION_MISMATCH,
                "The tax registration does not belong to this partner for this legal entity.",
                new Dictionary<string, string> { ["taxRegistrationId"] = "An active registration of this partner in the legal entity country is required." });
        }

        return registration;
    }

    internal static decimal? CreditLimit(decimal? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is < 0 or >= 10_000_000_000_000_000m)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A credit limit is zero or greater with at most two decimals.",
                new Dictionary<string, string> { ["creditLimit"] = "Zero or greater, at most two decimals." });
        }

        return Math.Round(value.Value, 2, MidpointRounding.AwayFromZero);
    }

    internal static async Task<CustomerProfile> RequireCustomerProfile(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var profiles = database.CustomerProfiles
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId);

        if (legalEntityId is { } entityId)
        {
            return await profiles.SingleOrDefaultAsync(x => x.LegalEntityId == entityId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The customer profile does not exist.");
        }

        var matches = await profiles
            .OrderBy(x => x.LegalEntityId)
            .Take(2)
            .ToListAsync(cancellationToken);

        return matches.Count switch
        {
            0 => throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The customer profile does not exist."),
            1 => matches[0],
            _ => throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The partner holds customer profiles in more than one legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required when more than one profile exists." }),
        };
    }

    internal static async Task<SupplierProfile> RequireSupplierProfile(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var profiles = database.SupplierProfiles
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId);

        if (legalEntityId is { } entityId)
        {
            return await profiles.SingleOrDefaultAsync(x => x.LegalEntityId == entityId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The supplier profile does not exist.");
        }

        var matches = await profiles
            .OrderBy(x => x.LegalEntityId)
            .Take(2)
            .ToListAsync(cancellationToken);

        return matches.Count switch
        {
            0 => throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The supplier profile does not exist."),
            1 => matches[0],
            _ => throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The partner holds supplier profiles in more than one legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required when more than one profile exists." }),
        };
    }

    internal static async Task<CustomerProfileResponse> CustomerView(
        MasterDataDbContext database,
        Guid tenantId,
        CustomerProfile profile,
        CancellationToken cancellationToken)
    {
        var term = await LoadPaymentTerm(database, tenantId, profile.PaymentTermId, cancellationToken);
        return CustomerView(profile, term);
    }

    internal static CustomerProfileResponse CustomerView(CustomerProfile profile, PaymentTerm? term) => new(
        profile.PartnerId,
        profile.LegalEntityId,
        profile.CreditLimit,
        profile.PaymentTermId,
        term?.Code,
        profile.TaxCode,
        profile.SalesCurrencyCode,
        profile.PriceListId,
        profile.CreditLimitReference,
        profile.IsActive,
        profile.Version,
        DueDatePreview(term));

    internal static async Task<SupplierProfileResponse> SupplierView(
        MasterDataDbContext database,
        Guid tenantId,
        SupplierProfile profile,
        CancellationToken cancellationToken)
    {
        var term = await LoadPaymentTerm(database, tenantId, profile.PaymentTermId, cancellationToken);
        return SupplierView(profile, term);
    }

    internal static SupplierProfileResponse SupplierView(SupplierProfile profile, PaymentTerm? term) => new(
        profile.PartnerId,
        profile.LegalEntityId,
        profile.PaymentTermId,
        term?.Code,
        profile.PurchasingCurrencyCode,
        profile.TaxRegistrationId,
        profile.IsActive,
        profile.Version);

    private static async Task<PaymentTerm?> LoadPaymentTerm(
        MasterDataDbContext database,
        Guid tenantId,
        Guid? paymentTermId,
        CancellationToken cancellationToken)
    {
        if (paymentTermId is not { } id)
        {
            return null;
        }

        return await database.PaymentTerms
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
    }

    private static DateOnly? DueDatePreview(PaymentTerm? term) => term is null
        ? null
        : PaymentTermsSupport.DueDate(
            term.DueDateRule,
            term.NetDays,
            DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime));
}
