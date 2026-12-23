using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class BusinessPartnerDirectory(MasterDataDbContext database) : IBusinessPartnerDirectory
{
    public async Task<BusinessPartnerSnapshot> Get(
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        var partner = await Find(tenantId, partnerId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner does not exist.");

        if (!partner.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_INACTIVE,
                $"The business partner {partner.Code} is inactive.",
                new Dictionary<string, string> { ["partnerId"] = partnerId.ToString() });
        }

        return partner;
    }

    public async Task<BusinessPartnerSnapshot?> Find(
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        var partner = await database.BusinessPartners
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == partnerId && x.TenantId == tenantId, cancellationToken);

        return partner is null
            ? null
            : new BusinessPartnerSnapshot(
                partner.Id,
                partner.Code,
                partner.Name,
                partner.IsCustomer,
                partner.IsSupplier,
                partner.IsActive,
                partner.LegalEntityId);
    }
}

public sealed class CustomerCreditSettingsReader(MasterDataDbContext database) : ICustomerCreditSettings
{
    public async Task<CustomerCreditSettings?> Get(
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var profile = await database.CustomerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.PartnerId == customerId
                    && x.LegalEntityId == legalEntityId,
                cancellationToken);

        if (profile is null)
        {
            return null;
        }

        string? paymentTermCode = null;

        if (profile.PaymentTermId is { } paymentTermId)
        {
            paymentTermCode = await database.PaymentTerms
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == paymentTermId)
                .Select(x => x.Code)
                .SingleOrDefaultAsync(cancellationToken);
        }

        var partnerCountry = await database.BusinessPartners
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == customerId)
            .Select(x => x.CountryCode)
            .SingleOrDefaultAsync(cancellationToken);
        var registrations = await database.TaxRegistrations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == customerId && x.IsActive)
            .ToListAsync(cancellationToken);
        var taxRegistration = registrations
            .OrderByDescending(x => string.Equals(x.CountryCode, partnerCountry, StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.TaxType, StringComparer.Ordinal)
            .ThenBy(x => x.RegistrationNumber, StringComparer.Ordinal)
            .Select(x => x.RegistrationNumber)
            .FirstOrDefault();

        return new CustomerCreditSettings(profile.CreditLimit, paymentTermCode, profile.IsActive, taxRegistration);
    }
}
