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

internal static class PartnerAddressesListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        MasterDataDbContext database,
        HttpContext httpContext,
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

        var items = rows.Select(MasterDataSupport.AddressView).ToList();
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
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var address = PartnerAddressWrite.Build(tenantId, partnerId, request);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var replaced = await PartnerAddressWrite.ClearDefaultAsync(database, tenantId, partnerId, address, cancellationToken);

        database.PartnerAddresses.Add(address);

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now);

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

        if (replaced is not null)
        {
            await auditTrail.Append(
                new AuditEntry(
                    "business-partner.address.default-cleared",
                    "partner_address",
                    replaced.Id,
                    replaced.LegalEntityId,
                    MasterDataSupport.AddressView(replaced),
                    MasterDataSupport.AddressView(replaced with { IsDefault = false, Version = replaced.Version + 1 })),
                cancellationToken);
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
            Line2 = OptionalText(request.Line2, 200, "line2"),
            City = MasterDataSupport.Name(request.City, 120, "city"),
            PostalCode = OptionalText(request.PostalCode, 20, "postalCode"),
            CountryCode = MasterDataSupport.CountryCode(request.CountryCode),
            IsDefault = isDefault,
        };
    }

    internal static async Task<PartnerAddress?> ClearDefaultAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        PartnerAddress address,
        CancellationToken cancellationToken)
    {
        if (!address.IsDefault)
        {
            return null;
        }

        var existing = await database.PartnerAddresses
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.PartnerId == partnerId
                && x.LegalEntityId == address.LegalEntityId
                && x.Role == address.Role
                && x.IsDefault)
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is null)
        {
            return null;
        }

        var updated = await database.PartnerAddresses
            .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == existing.Version)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsDefault, false)
                    .SetProperty(x => x.Version, existing.Version + 1),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {existing.Version}.",
                new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
        }

        return existing;
    }

    private static string Role(string? value)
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

    private static string? OptionalText(string? value, int maximumLength, string field)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();

        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length > maximumLength)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"The value may not exceed {maximumLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maximumLength} characters." });
        }

        return text;
    }
}
