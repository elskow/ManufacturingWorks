using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ContactCreateRequest(string? Name, string? Email, string? Phone, string? Role);

internal sealed record ContactUpdateRequest(string? Name, string? Email, string? Phone, string? Role, bool? IsActive);

internal static class PartnerContactsListEndpoint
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

        var query = database.PartnerContacts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows.Select(MasterDataSupport.ContactView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new PartnerContactPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class PartnerContactsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        ContactCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var contact = PartnerContactWrite.Build(tenantId, partnerId, request);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.PartnerContacts.Add(contact);

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.contact.create",
                "partner_contact",
                contact.Id,
                Guid.Empty,
                null,
                MasterDataSupport.ContactView(contact)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(contact.Version);
        return Results.Created(
            $"/api/v1/business-partners/{partnerId}/contacts/{contact.Id}",
            MasterDataSupport.ContactView(contact));
    }
}

internal static class PartnerContactsUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid contactId,
        ContactUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await database.PartnerContacts
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == contactId && x.TenantId == tenantId && x.PartnerId == partnerId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The partner contact does not exist.");

        if (request.Name is null
            && request.Email is null
            && request.Phone is null
            && request.Role is null
            && request.IsActive is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["name"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
        var name = request.Name is null ? existing.Name : MasterDataSupport.Name(request.Name, 120);
        var email = request.Email is null ? existing.Email : PartnerContactWrite.Email(request.Email);
        var phone = request.Phone is null ? existing.Phone : PartnerContactWrite.Phone(request.Phone);
        var role = request.Role is null ? existing.Role : PartnerContactWrite.Role(request.Role);
        var isActive = request.IsActive ?? existing.IsActive;

        if (email is null && phone is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A contact needs an email address or a telephone number.",
                new Dictionary<string, string>
                {
                    ["email"] = "Provide an email address or a telephone number.",
                    ["phone"] = "Provide an email address or a telephone number.",
                });
        }

        if (name == existing.Name
            && email == existing.Email
            && phone == existing.Phone
            && role == existing.Role
            && isActive == existing.IsActive)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.ContactView(existing));
        }

        var after = existing with
        {
            Name = name,
            Email = email,
            Phone = phone,
            Role = role,
            IsActive = isActive,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.PartnerContacts
            .Where(x => x.Id == contactId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Name, name)
                    .SetProperty(x => x.Email, email)
                    .SetProperty(x => x.Phone, phone)
                    .SetProperty(x => x.Role, role)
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

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.contact.update",
                "partner_contact",
                contactId,
                Guid.Empty,
                MasterDataSupport.ContactView(existing),
                MasterDataSupport.ContactView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.ContactView(after));
    }
}

internal static class PartnerContactsDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid contactId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await database.PartnerContacts
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == contactId && x.TenantId == tenantId && x.PartnerId == partnerId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The partner contact does not exist.");

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);

        if (!existing.IsActive)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.ContactView(existing));
        }

        var after = existing with
        {
            IsActive = false,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.PartnerContacts
            .Where(x => x.Id == contactId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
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
                "business-partner.contact.deactivate",
                "partner_contact",
                contactId,
                Guid.Empty,
                MasterDataSupport.ContactView(existing),
                MasterDataSupport.ContactView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.ContactView(after));
    }
}

internal static class PartnerContactWrite
{
    internal static PartnerContact Build(Guid tenantId, Guid partnerId, ContactCreateRequest request)
    {
        var name = MasterDataSupport.Name(request.Name, 120);
        var email = Email(request.Email);
        var phone = Phone(request.Phone);
        var role = Role(request.Role);

        if (email is null && phone is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A contact needs an email address or a telephone number.",
                new Dictionary<string, string>
                {
                    ["email"] = "Provide an email address or a telephone number.",
                    ["phone"] = "Provide an email address or a telephone number.",
                });
        }

        return new PartnerContact
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            PartnerId = partnerId,
            Name = name,
            Email = email,
            Phone = phone,
            Role = role,
            IsActive = true,
        };
    }

    internal static string? Email(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var email = value.Trim();

        if (email.Length == 0)
        {
            return null;
        }

        var at = email.IndexOf('@');

        if (email.Length > 254
            || at <= 0
            || at == email.Length - 1
            || email.Any(character => char.IsWhiteSpace(character) || character == ','))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The email address is not valid.",
                new Dictionary<string, string> { ["email"] = "A valid email address of at most 254 characters." });
        }

        return email;
    }

    internal static string? Phone(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var phone = value.Trim();

        if (phone.Length == 0)
        {
            return null;
        }

        if (phone.Length > 32
            || phone.Any(character => !char.IsAsciiDigit(character)
                && character is not ('+' or '-' or '(' or ')' or ' ' or '.')))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The phone number is not valid.",
                new Dictionary<string, string> { ["phone"] = "Digits, space, and + - ( ) . only, at most 32 characters." });
        }

        return phone;
    }

    internal static string? Role(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var role = value.Trim();

        if (role.Length == 0)
        {
            return null;
        }

        if (role.Length > 32)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A contact role may not exceed 32 characters.",
                new Dictionary<string, string> { ["role"] = "At most 32 characters." });
        }

        return role;
    }
}
