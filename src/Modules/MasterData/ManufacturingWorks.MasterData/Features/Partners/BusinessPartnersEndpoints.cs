using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record BusinessPartnerCreateRequest(
    string? Code,
    string? Name,
    string? CountryCode,
    bool? IsCustomer,
    bool? IsSupplier,
    Guid? LegalEntityId,
    IReadOnlyList<AddressCreateRequest>? Addresses,
    IReadOnlyList<ContactCreateRequest>? Contacts);

internal sealed record BusinessPartnerPatchRequest(
    string? Name,
    string? CountryCode,
    bool? IsCustomer,
    bool? IsSupplier,
    bool? IsActive,
    JsonElement LegalEntityId);

internal static class BusinessPartnersListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid? legalEntityId,
        bool? customer,
        bool? supplier,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);
        var limit = httpContext.Request.Limit();
        var wantsCustomer = customer == true;
        var wantsSupplier = supplier == true;

        if ((wantsCustomer || wantsSupplier) && legalEntityId is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "A profile filter requires a legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required with customer or supplier." });
        }

        var query = database.BusinessPartners
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entityId)
        {
            await MasterDataSupport.AuthorizeLegalEntity(
                legalEntities,
                scopeAuthorizer,
                tenantId,
                entityId,
                MasterDataPermissions.PartnerRead,
                cancellationToken);
            query = query.Where(partner =>
                (!wantsCustomer && !wantsSupplier
                    ? (database.CustomerProfiles.Any(profile =>
                            profile.TenantId == tenantId
                            && profile.PartnerId == partner.Id
                            && profile.LegalEntityId == entityId
                            && profile.IsActive)
                        || database.SupplierProfiles.Any(profile =>
                            profile.TenantId == tenantId
                            && profile.PartnerId == partner.Id
                            && profile.LegalEntityId == entityId
                            && profile.IsActive))
                    : true)
                && (!wantsCustomer || database.CustomerProfiles.Any(profile =>
                    profile.TenantId == tenantId
                    && profile.PartnerId == partner.Id
                    && profile.LegalEntityId == entityId
                    && profile.IsActive))
                && (!wantsSupplier || database.SupplierProfiles.Any(profile =>
                    profile.TenantId == tenantId
                    && profile.PartnerId == partner.Id
                    && profile.LegalEntityId == entityId
                    && profile.IsActive)));
        }

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var ids = rows.Select(x => x.Id).ToList();

        var customerPartnerIds = ids.Count == 0
            ? new List<Guid>()
            : await database.CustomerProfiles
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && ids.Contains(x.PartnerId))
                .Select(x => x.PartnerId)
                .Distinct()
                .ToListAsync(cancellationToken);

        var supplierPartnerIds = ids.Count == 0
            ? new List<Guid>()
            : await database.SupplierProfiles
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && ids.Contains(x.PartnerId))
                .Select(x => x.PartnerId)
                .Distinct()
                .ToListAsync(cancellationToken);

        var customers = customerPartnerIds.ToHashSet();
        var suppliers = supplierPartnerIds.ToHashSet();

        var items = rows
            .Select(partner => MasterDataSupport.PartnerView(
                partner,
                customers.Contains(partner.Id),
                suppliers.Contains(partner.Id)))
            .ToList();

        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new BusinessPartnerPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class BusinessPartnersCreateEndpoint
{
    internal static async Task<IResult> Handle(
        BusinessPartnerCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name, 200);
        var countryCode = MasterDataSupport.CountryCode(request.CountryCode);
        var now = DateTimeOffset.UtcNow;

        if (request.LegalEntityId is { } linkedEntityId)
        {
            await legalEntities.GetForTenant(tenantId, linkedEntityId, cancellationToken);
        }

        var partner = new BusinessPartner
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            CountryCode = countryCode,
            IsCustomer = request.IsCustomer ?? false,
            IsSupplier = request.IsSupplier ?? false,
            LegalEntityId = request.LegalEntityId,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.BusinessPartners.Add(partner);

        var defaults = new HashSet<(Guid LegalEntityId, string Role)>();

        foreach (var addressRequest in request.Addresses ?? [])
        {
            var address = PartnerAddressWrite.Build(tenantId, partner.Id, addressRequest);
            await MasterDataSupport.AuthorizeLegalEntity(
                legalEntities,
                scopeAuthorizer,
                tenantId,
                address.LegalEntityId,
                MasterDataPermissions.PartnerManage,
                cancellationToken);

            if (address.IsDefault && !defaults.Add((address.LegalEntityId, address.Role)))
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                    "A partner has one default address per role and legal entity.",
                    new Dictionary<string, string> { ["role"] = address.Role });
            }

            database.PartnerAddresses.Add(address);
        }

        foreach (var contactRequest in request.Contacts ?? [])
        {
            database.PartnerContacts.Add(PartnerContactWrite.Build(tenantId, partner.Id, contactRequest));
        }

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            if (DatabaseErrors.UniqueViolationConstraint(exception) is { } constraint
                && constraint.Contains("partner_addresses", StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                    "A partner has one default address per role and legal entity.");
            }

            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.create",
                "business_partner",
                partner.Id,
                Guid.Empty,
                null,
                MasterDataSupport.PartnerView(partner, false, false)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(partner.Version);
        return Results.Created(
            $"/api/v1/business-partners/{partner.Id}",
            MasterDataSupport.PartnerView(partner, false, false));
    }
}

internal static class BusinessPartnersGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var hasCustomerProfile = await database.CustomerProfiles
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.PartnerId == partnerId, cancellationToken);
        var hasSupplierProfile = await database.SupplierProfiles
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.PartnerId == partnerId, cancellationToken);
        var bankAccounts = await database.BusinessPartnerBankAccounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId)
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        httpContext.SetVersionHeader(partner.Version);
        return Results.Ok(MasterDataSupport.PartnerView(
            partner,
            hasCustomerProfile,
            hasSupplierProfile,
            bankAccounts.Select(MasterDataSupport.BankAccountView).ToList()));
    }
}

internal static class BusinessPartnersPatchEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        BusinessPartnerPatchRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<IBusinessPartnerUsageReader> usageReaders,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, partner.Version);
        var (hasLinkedEntity, requestedLinkedEntityId) = MasterDataSupport.OptionalGuid(request.LegalEntityId, "legalEntityId");

        if (hasLinkedEntity && requestedLinkedEntityId is { } linkedEntityId)
        {
            await MasterDataSupport.AuthorizeLegalEntity(
                legalEntities,
                scopeAuthorizer,
                tenantId,
                linkedEntityId,
                MasterDataPermissions.PartnerManage,
                cancellationToken);
        }

        if (request.Name is null
            && request.CountryCode is null
            && request.IsCustomer is null
            && request.IsSupplier is null
            && request.IsActive is null
            && !hasLinkedEntity)
        {
            throw new Rejection(RejectionCodes.MASTERDATA_VALUE_INVALID, "A business partner update carries at least one field.");
        }

        var name = request.Name is null ? partner.Name : MasterDataSupport.Name(request.Name, 200);
        var countryCode = request.CountryCode is null
            ? partner.CountryCode
            : MasterDataSupport.CountryCode(request.CountryCode);
        var isCustomer = request.IsCustomer ?? partner.IsCustomer;
        var isSupplier = request.IsSupplier ?? partner.IsSupplier;
        var isActive = request.IsActive ?? partner.IsActive;
        var legalEntityId = hasLinkedEntity ? requestedLinkedEntityId : partner.LegalEntityId;

        if (partner.IsActive && !isActive)
        {
            foreach (var usageReader in usageReaders)
            {
                if (await usageReader.HasOpenOrActiveDocumentsAsync(tenantId, partnerId, cancellationToken))
                {
                    throw new Rejection(
                        RejectionCodes.MASTERDATA_PARTNER_IN_USE,
                        "The business partner is referenced by open accounting balances or active documents.",
                        new Dictionary<string, string> { ["partnerId"] = partnerId.ToString() });
                }
            }
        }

        if (!isCustomer)
        {
            var hasProfile = await database.CustomerProfiles
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.PartnerId == partnerId && x.IsActive, cancellationToken);

            if (hasProfile)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PARTNER_PROFILE_REQUIRED,
                    "The partner holds a customer profile; the customer flag cannot be cleared.",
                    new Dictionary<string, string> { ["isCustomer"] = "Remove the profile first." });
            }
        }

        if (!isSupplier)
        {
            var hasProfile = await database.SupplierProfiles
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.PartnerId == partnerId && x.IsActive, cancellationToken);

            if (hasProfile)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PARTNER_PROFILE_REQUIRED,
                    "The partner holds a supplier profile; the supplier flag cannot be cleared.",
                    new Dictionary<string, string> { ["isSupplier"] = "Remove the profile first." });
            }
        }

        var hasCustomerProfile = await database.CustomerProfiles
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.PartnerId == partnerId, cancellationToken);
        var hasSupplierProfile = await database.SupplierProfiles
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.PartnerId == partnerId, cancellationToken);

        var changed = name != partner.Name
            || countryCode != partner.CountryCode
            || isCustomer != partner.IsCustomer
            || isSupplier != partner.IsSupplier
            || isActive != partner.IsActive
            || legalEntityId != partner.LegalEntityId;

        if (!changed)
        {
            httpContext.SetVersionHeader(partner.Version);
            return Results.Ok(MasterDataSupport.PartnerView(partner, hasCustomerProfile, hasSupplierProfile));
        }

        var now = DateTimeOffset.UtcNow;
        var after = partner with
        {
            Name = name,
            CountryCode = countryCode,
            IsCustomer = isCustomer,
            IsSupplier = isSupplier,
            IsActive = isActive,
            LegalEntityId = legalEntityId,
            Version = partner.Version + 1,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.BusinessPartners
            .Where(x => x.Id == partnerId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Name, after.Name)
                    .SetProperty(x => x.CountryCode, after.CountryCode)
                    .SetProperty(x => x.IsCustomer, after.IsCustomer)
                    .SetProperty(x => x.IsSupplier, after.IsSupplier)
                    .SetProperty(x => x.IsActive, after.IsActive)
                    .SetProperty(x => x.LegalEntityId, after.LegalEntityId)
                    .SetProperty(x => x.Version, after.Version)
                    .SetProperty(x => x.UpdatedAt, after.UpdatedAt),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {partner.Version}.",
                new Dictionary<string, string> { ["version"] = partner.Version.ToString() });
        }

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, after, now, partner, httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.update",
                "business_partner",
                partner.Id,
                Guid.Empty,
                MasterDataSupport.PartnerView(partner, hasCustomerProfile, hasSupplierProfile),
                MasterDataSupport.PartnerView(after, hasCustomerProfile, hasSupplierProfile)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.PartnerView(after, hasCustomerProfile, hasSupplierProfile));
    }
}
