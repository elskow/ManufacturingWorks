using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record TaxRegistrationCreateRequest(string? CountryCode, string? TaxType, string? Number);

internal static class TaxRegistrationsListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);

        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        var limit = MasterDataSupport.Limit(httpContext.Request);

        var query = database.TaxRegistrations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId);

        if (MasterDataSupport.Cursor(httpContext.Request) is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await MasterDataSupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var items = rows.Select(MasterDataSupport.TaxRegistrationView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? MasterDataSupport.EncodeCursor(rows[^1].Id) : null;

        return Results.Ok(new TaxRegistrationPageResponse(items, new PageMetadata(nextCursor, hasMore)));
    }
}

internal static class TaxRegistrationsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        TaxRegistrationCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var registration = TaxRegistrationWrite.Build(tenantId, partnerId, request);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.TaxRegistrations.Add(registration);

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (MasterDataSupport.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "MASTERDATA_TAX_REGISTRATION_DUPLICATE",
                $"The partner already holds a {registration.TaxType} registration for {registration.CountryCode}.",
                new Dictionary<string, string>
                {
                    ["countryCode"] = registration.CountryCode,
                    ["taxType"] = registration.TaxType,
                });
        }

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.tax-registration.create",
                "tax_registration",
                registration.Id,
                Guid.Empty,
                null,
                MasterDataSupport.TaxRegistrationView(registration)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{registration.Version}\"";
        return Results.Created(
            $"/api/v1/business-partners/{partnerId}/tax-registrations/{registration.Id}",
            MasterDataSupport.TaxRegistrationView(registration));
    }
}

internal static class TaxRegistrationWrite
{
    internal static TaxRegistration Build(Guid tenantId, Guid partnerId, TaxRegistrationCreateRequest request)
    {
        var countryCode = MasterDataSupport.CountryCode(request.CountryCode);
        var taxType = TaxType(request.TaxType);
        var number = Number(countryCode, taxType, request.Number);

        return new TaxRegistration
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            PartnerId = partnerId,
            CountryCode = countryCode,
            TaxType = taxType,
            RegistrationNumber = number,
            IsActive = true,
        };
    }

    private static string TaxType(string? value)
    {
        var taxType = value?.Trim().ToUpperInvariant() ?? "";

        if (!TaxTypes.All.Contains(taxType))
        {
            throw new Rejection(
                "MASTERDATA_TAX_TYPE_INVALID",
                "The tax type is VAT, EXCISE, or OTHER.",
                new Dictionary<string, string> { ["taxType"] = "VAT, EXCISE, or OTHER." });
        }

        return taxType;
    }

    private static string Number(string countryCode, string taxType, string? value)
    {
        var number = value?.Trim().ToUpperInvariant() ?? "";

        if (countryCode == "DE" && taxType == TaxTypes.Vat)
        {
            var digits = number.StartsWith("DE", StringComparison.Ordinal) ? number[2..] : number;

            if (digits.Length == 9 && digits.All(char.IsAsciiDigit))
            {
                return $"DE{digits}";
            }
        }
        else if (countryCode == "ID")
        {
            var digits = number.Replace(".", "").Replace("-", "").Replace(" ", "");

            if (digits.Length is 15 or 16 && digits.All(char.IsAsciiDigit))
            {
                return digits;
            }
        }
        else if (number.Length is >= 6 and <= 32 && number.All(char.IsAsciiLetterOrDigit))
        {
            return number;
        }

        throw new Rejection(
            "MASTERDATA_TAX_NUMBER_INVALID",
            "The registration number does not match the country's tax-number format.",
            new Dictionary<string, string> { ["number"] = "Check the country-specific registration number format." });
    }
}
