using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ContactCreateRequest(string? Name, string? Email, string? Phone, string? Role);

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
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now);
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

        return Results.Created(
            $"/api/v1/business-partners/{partnerId}/contacts/{contact.Id}",
            MasterDataSupport.ContactView(contact));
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
            PartnerId = partnerId,
            Name = name,
            Email = email,
            Phone = phone,
            Role = role,
        };
    }

    private static string? Email(string? value)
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

    private static string? Phone(string? value)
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

    private static string? Role(string? value)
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
