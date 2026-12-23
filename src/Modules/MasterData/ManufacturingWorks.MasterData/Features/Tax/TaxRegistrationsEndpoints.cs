using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record TaxRegistrationCreateRequest(string? CountryCode, string? TaxType, string? Number);

internal sealed record TaxRegistrationUpdateRequest(
    string? CountryCode,
    string? TaxType,
    string? Number,
    bool? IsActive);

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

        var limit = httpContext.Request.Limit();

        var query = database.TaxRegistrations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows.Select(MasterDataSupport.TaxRegistrationView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new TaxRegistrationPageResponse(items, new PageMetaView(nextCursor, hasMore)));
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
        PartnerProfileWrite.RequirePartnerActive(partner);
        var registration = TaxRegistrationWrite.Build(tenantId, partnerId, request);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.TaxRegistrations.Add(registration);

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TAX_REGISTRATION_DUPLICATE,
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

        httpContext.SetVersionHeader(registration.Version);
        return Results.Created(
            $"/api/v1/business-partners/{partnerId}/tax-registrations",
            MasterDataSupport.TaxRegistrationView(registration));
    }
}

internal static class TaxRegistrationsUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid registrationId,
        TaxRegistrationUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await database.TaxRegistrations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == registrationId && x.TenantId == tenantId && x.PartnerId == partnerId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The tax registration does not exist.");

        if (request.CountryCode is null
            && request.TaxType is null
            && request.Number is null
            && request.IsActive is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["number"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
        var countryCode = request.CountryCode is null
            ? existing.CountryCode
            : MasterDataSupport.CountryCode(request.CountryCode);
        var taxType = request.TaxType is null ? existing.TaxType : TaxRegistrationWrite.TaxType(request.TaxType);
        var number = TaxRegistrationWrite.Number(countryCode, taxType, request.Number ?? existing.RegistrationNumber);
        var isActive = request.IsActive ?? existing.IsActive;

        if (countryCode == existing.CountryCode
            && taxType == existing.TaxType
            && number == existing.RegistrationNumber
            && isActive == existing.IsActive)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.TaxRegistrationView(existing));
        }

        var after = existing with
        {
            CountryCode = countryCode,
            TaxType = taxType,
            RegistrationNumber = number,
            IsActive = isActive,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var updated = await database.TaxRegistrations
                .Where(x => x.Id == registrationId && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.CountryCode, countryCode)
                        .SetProperty(x => x.TaxType, taxType)
                        .SetProperty(x => x.RegistrationNumber, number)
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
                RejectionCodes.MASTERDATA_TAX_REGISTRATION_DUPLICATE,
                $"The partner already holds a {taxType} registration for {countryCode}.",
                new Dictionary<string, string>
                {
                    ["countryCode"] = countryCode,
                    ["taxType"] = taxType,
                });
        }

        var eventId = Guid.NewGuid();
        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.tax-registration.update",
                "tax_registration",
                registrationId,
                Guid.Empty,
                MasterDataSupport.TaxRegistrationView(existing),
                MasterDataSupport.TaxRegistrationView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.TaxRegistrationView(after));
    }
}

internal static class TaxRegistrationsDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid registrationId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await database.TaxRegistrations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == registrationId && x.TenantId == tenantId && x.PartnerId == partnerId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The tax registration does not exist.");

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);

        if (!existing.IsActive)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.TaxRegistrationView(existing));
        }

        var after = existing with
        {
            IsActive = false,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.TaxRegistrations
            .Where(x => x.Id == registrationId && x.TenantId == tenantId && x.Version == expectedVersion)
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
                "business-partner.tax-registration.deactivate",
                "tax_registration",
                registrationId,
                Guid.Empty,
                MasterDataSupport.TaxRegistrationView(existing),
                MasterDataSupport.TaxRegistrationView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.TaxRegistrationView(after));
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

    internal static string TaxType(string? value)
    {
        var taxType = value?.Trim().ToUpperInvariant() ?? "";

        if (!TaxTypes.All.Contains(taxType))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TAX_TYPE_INVALID,
                "The tax type is VAT, EXCISE, OTHER, NPWP, or NIK.",
                new Dictionary<string, string> { ["taxType"] = "VAT, EXCISE, OTHER, NPWP, or NIK." });
        }

        return taxType;
    }

    internal static string Number(string countryCode, string taxType, string? value)
    {
        var number = value?.Trim().ToUpperInvariant() ?? "";

        if (taxType is TaxTypes.Npwp or TaxTypes.Nik)
        {
            if (countryCode != "ID")
            {
                throw InvalidTaxNumber(
                    taxType,
                    "NPWP and NIK are Indonesian tax identity formats.");
            }

            var digits = number.Replace(".", "").Replace("-", "").Replace(" ", "");

            if (taxType == TaxTypes.Nik && digits.Length == 16 && digits.All(char.IsAsciiDigit)
                || taxType == TaxTypes.Npwp && digits.Length is 15 or 16 && digits.All(char.IsAsciiDigit))
            {
                return digits;
            }

            throw InvalidTaxNumber(
                taxType,
                taxType == TaxTypes.Nik
                    ? "A NIK has exactly 16 digits."
                    : "An NPWP has 15 or 16 digits after removing punctuation.");
        }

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
        else if (number.Length is >= 4 and <= 32
            && number.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.'))
        {
            return number;
        }

        throw InvalidTaxNumber(taxType, "The registration number does not match the country's tax-number format.");
    }

    private static Rejection InvalidTaxNumber(string taxType, string message) =>
        new(
            RejectionCodes.MASTERDATA_TAX_NUMBER_INVALID,
            message,
            new Dictionary<string, string>
            {
                ["number"] = "Check the country-specific registration number format.",
                ["taxType"] = taxType,
            });
}
