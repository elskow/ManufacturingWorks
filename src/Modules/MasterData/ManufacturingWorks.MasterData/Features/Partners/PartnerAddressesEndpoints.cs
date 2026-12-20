using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record AddressCreateRequest(
    string? Role,
    Guid? LegalEntityId,
    string? Line1,
    string? Line2,
    string? City,
    string? PostalCode,
    string? CountryCode,
    bool? IsDefault,
    bool? IsDefaultBilling,
    bool? IsDefaultShipping);

internal sealed record AddressUpdateRequest(
    string? Role,
    Guid? LegalEntityId,
    string? Line1,
    string? Line2,
    string? City,
    string? PostalCode,
    string? CountryCode,
    bool? IsDefault,
    bool? IsDefaultBilling,
    bool? IsDefaultShipping,
    bool? IsActive);

internal static class PartnerAddressesListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);

        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        var limit = httpContext.Request.Limit();

        var query = database.PartnerAddresses
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var visibility = new Dictionary<Guid, bool>();

        foreach (var legalEntityId in rows.Select(x => x.LegalEntityId).Distinct())
        {
            visibility[legalEntityId] = await scopeAuthorizer.Allows(
                MasterDataPermissions.PartnerRead,
                legalEntityId,
                cancellationToken);
        }

        var visible = rows.Where(x => visibility[x.LegalEntityId]).ToList();
        var items = visible.Select(MasterDataSupport.AddressView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new PartnerAddressPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class PartnerAddressesCreateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        AddressCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var address = PartnerAddressWrite.Build(tenantId, partnerId, request);
        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            address.LegalEntityId,
            MasterDataPermissions.PartnerManage,
            cancellationToken);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (address.IsDefault
            && await database.PartnerAddresses
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.PartnerId == partnerId
                        && x.LegalEntityId == address.LegalEntityId
                        && x.Role == address.Role
                        && x.IsDefault,
                    cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                "A default address for this partner, legal entity, and role already exists.",
                new Dictionary<string, string> { ["role"] = address.Role });
        }

        database.PartnerAddresses.Add(address);

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                "A default address for this partner, legal entity, and role already exists.",
                new Dictionary<string, string> { ["role"] = address.Role });
        }

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.address.create",
                "partner_address",
                address.Id,
                address.LegalEntityId,
                null,
                MasterDataSupport.AddressView(address)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(address.Version);
        return Results.Created(
            $"/api/v1/business-partners/{partnerId}/addresses/{address.Id}",
            MasterDataSupport.AddressView(address));
    }
}

internal static class PartnerAddressesUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid addressId,
        AddressUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await database.PartnerAddresses
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == addressId && x.TenantId == tenantId && x.PartnerId == partnerId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The partner address does not exist.");

        if (request.Role is null
            && request.LegalEntityId is null
            && request.Line1 is null
            && request.Line2 is null
            && request.City is null
            && request.PostalCode is null
            && request.CountryCode is null
            && request.IsDefault is null
            && request.IsDefaultBilling is null
            && request.IsDefaultShipping is null
            && request.IsActive is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["line1"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
        var legalEntityId = request.LegalEntityId ?? existing.LegalEntityId;

        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            existing.LegalEntityId,
            MasterDataPermissions.PartnerManage,
            cancellationToken);

        if (legalEntityId != existing.LegalEntityId)
        {
            await MasterDataSupport.AuthorizeLegalEntity(
                legalEntities,
                scopeAuthorizer,
                tenantId,
                legalEntityId,
                MasterDataPermissions.PartnerManage,
                cancellationToken);
        }

        if (request.IsDefaultBilling == true && request.IsDefaultShipping == true)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                "An address carries one role and cannot default both billing and shipping.",
                new Dictionary<string, string> { ["isDefault"] = "One default role per address." });
        }

        var role = request.Role is null ? existing.Role : PartnerAddressWrite.Role(request.Role);
        var line1 = request.Line1 is null ? existing.Line1 : MasterDataSupport.Name(request.Line1, 200, "line1");
        var line2 = request.Line2 is null
            ? existing.Line2
            : MasterDataSupport.OptionalText(request.Line2, 200, "line2");
        var city = request.City is null ? existing.City : MasterDataSupport.Name(request.City, 120, "city");
        var postalCode = request.PostalCode is null
            ? existing.PostalCode
            : MasterDataSupport.OptionalText(request.PostalCode, 20, "postalCode");
        var countryCode = request.CountryCode is null
            ? existing.CountryCode
            : MasterDataSupport.CountryCode(request.CountryCode);
        var isActive = request.IsActive ?? existing.IsActive;
        var flaggedDefault = role switch
        {
            AddressRoles.Billing => request.IsDefaultBilling,
            AddressRoles.Shipping => request.IsDefaultShipping,
            _ => null,
        };
        var isDefault = role != AddressRoles.Registered && (request.IsDefault ?? flaggedDefault ?? existing.IsDefault);

        if (!isActive)
        {
            isDefault = false;
        }

        if (role == existing.Role
            && legalEntityId == existing.LegalEntityId
            && line1 == existing.Line1
            && line2 == existing.Line2
            && city == existing.City
            && postalCode == existing.PostalCode
            && countryCode == existing.CountryCode
            && isDefault == existing.IsDefault
            && isActive == existing.IsActive)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.AddressView(existing));
        }

        if (isDefault
            && await database.PartnerAddresses
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.PartnerId == partnerId
                        && x.LegalEntityId == legalEntityId
                        && x.Role == role
                        && x.IsDefault
                        && x.Id != addressId,
                    cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                "A default address for this partner, legal entity, and role already exists.",
                new Dictionary<string, string> { ["role"] = role });
        }

        var after = existing with
        {
            Role = role,
            LegalEntityId = legalEntityId,
            Line1 = line1,
            Line2 = line2,
            City = city,
            PostalCode = postalCode,
            CountryCode = countryCode,
            IsDefault = isDefault,
            IsActive = isActive,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var updated = await database.PartnerAddresses
                .Where(x => x.Id == addressId && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Role, role)
                        .SetProperty(x => x.LegalEntityId, legalEntityId)
                        .SetProperty(x => x.Line1, line1)
                        .SetProperty(x => x.Line2, line2)
                        .SetProperty(x => x.City, city)
                        .SetProperty(x => x.PostalCode, postalCode)
                        .SetProperty(x => x.CountryCode, countryCode)
                        .SetProperty(x => x.IsDefault, isDefault)
                        .SetProperty(x => x.IsActive, isActive)
                        .SetProperty(x => x.Version, after.Version),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                "A default address for this partner, legal entity, and role already exists.",
                new Dictionary<string, string> { ["role"] = role });
        }

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.address.update",
                "partner_address",
                addressId,
                legalEntityId,
                MasterDataSupport.AddressView(existing),
                MasterDataSupport.AddressView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.AddressView(after));
    }
}

internal static class PartnerAddressesDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid addressId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await database.PartnerAddresses
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == addressId && x.TenantId == tenantId && x.PartnerId == partnerId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The partner address does not exist.");

        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            existing.LegalEntityId,
            MasterDataPermissions.PartnerManage,
            cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);

        if (!existing.IsActive)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.AddressView(existing));
        }

        var after = existing with
        {
            IsActive = false,
            IsDefault = false,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.PartnerAddresses
            .Where(x => x.Id == addressId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.IsDefault, false)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {existing.Version}.",
                new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
        }

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.address.deactivate",
                "partner_address",
                addressId,
                existing.LegalEntityId,
                MasterDataSupport.AddressView(existing),
                MasterDataSupport.AddressView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.AddressView(after));
    }
}

internal static class PartnerAddressWrite
{
    internal static PartnerAddress Build(Guid tenantId, Guid partnerId, AddressCreateRequest request)
    {
        var role = Role(request.Role);
        var legalEntityId = request.LegalEntityId ?? Guid.Empty;

        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "A legal entity is required for a partner address.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (request.IsDefaultBilling == true && request.IsDefaultShipping == true)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ADDRESS_DEFAULT_CONFLICT,
                "An address carries one role and cannot default both billing and shipping.",
                new Dictionary<string, string> { ["isDefault"] = "One default role per address." });
        }

        var flaggedDefault = role switch
        {
            AddressRoles.Billing => request.IsDefaultBilling,
            AddressRoles.Shipping => request.IsDefaultShipping,
            _ => null,
        };

        var isDefault = role != AddressRoles.Registered && (request.IsDefault ?? flaggedDefault ?? false);

        return new PartnerAddress
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            PartnerId = partnerId,
            Role = role,
            LegalEntityId = legalEntityId,
            Line1 = MasterDataSupport.Name(request.Line1, 200, "line1"),
            Line2 = MasterDataSupport.OptionalText(request.Line2, 200, "line2"),
            City = MasterDataSupport.Name(request.City, 120, "city"),
            PostalCode = MasterDataSupport.OptionalText(request.PostalCode, 20, "postalCode"),
            CountryCode = MasterDataSupport.CountryCode(request.CountryCode),
            IsDefault = isDefault,
            IsActive = true,
        };
    }

    internal static string Role(string? value)
    {
        var role = value?.Trim().ToLowerInvariant() ?? "";

        if (role is not (AddressRoles.Billing or AddressRoles.Shipping or AddressRoles.Registered))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ADDRESS_ROLE_INVALID,
                "An address role is billing, shipping, or registered.",
                new Dictionary<string, string> { ["role"] = "billing, shipping, or registered." });
        }

        return role;
    }
}
