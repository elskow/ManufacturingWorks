using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record CustomerProfileWriteRequest(
    Guid? LegalEntityId,
    decimal? CreditLimit,
    Guid? PaymentTermId,
    string? PaymentTermCode,
    string? TaxCode,
    bool? IsActive);

internal sealed record SupplierProfileWriteRequest(
    Guid? LegalEntityId,
    Guid? PaymentTermId,
    string? PaymentTermCode,
    bool? IsActive);

internal static class CustomerProfileGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);

        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        var profile = await PartnerProfileWrite.RequireCustomerProfile(
            database,
            tenantId,
            partnerId,
            legalEntityId,
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{profile.Version}\"";
        return Results.Ok(await PartnerProfileWrite.CustomerView(database, tenantId, profile, cancellationToken));
    }
}

internal static class CustomerProfilePutEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        CustomerProfileWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection(
                "MASTERDATA_PARTNER_PROFILE_REQUIRED",
                "The partner does not carry the customer role.",
                new Dictionary<string, string> { ["isCustomer"] = "Set the customer flag on the partner first." });
        }

        var entityId = PartnerProfileWrite.ResolveLegalEntity(legalEntityId, request.LegalEntityId);
        var paymentTerm = await PartnerProfileWrite.ResolvePaymentTerm(
            database,
            tenantId,
            request.PaymentTermId,
            request.PaymentTermCode,
            cancellationToken);
        var creditLimit = PartnerProfileWrite.CreditLimit(request.CreditLimit);
        var taxCode = MasterDataSupport.TaxCode(request.TaxCode);

        var existing = await database.CustomerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.PartnerId == partnerId && x.LegalEntityId == entityId,
                cancellationToken);

        var isActive = request.IsActive ?? existing?.IsActive ?? true;
        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();
        CustomerProfile profile;
        object? before = null;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (existing is null)
        {
            profile = new CustomerProfile
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PartnerId = partnerId,
                LegalEntityId = entityId,
                CreditLimit = creditLimit,
                PaymentTermId = paymentTerm?.Id,
                TaxCode = taxCode,
                IsActive = isActive,
                Version = 1,
            };

            database.CustomerProfiles.Add(profile);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (MasterDataSupport.IsUniqueViolation(exception))
            {
                throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The customer profile was created concurrently.");
            }
        }
        else
        {
            var expectedVersion = MasterDataSupport.VersionOrCurrent(httpContext.Request, existing.Version);
            before = await PartnerProfileWrite.CustomerView(database, tenantId, existing, cancellationToken);

            profile = existing with
            {
                CreditLimit = creditLimit,
                PaymentTermId = paymentTerm?.Id,
                TaxCode = taxCode,
                IsActive = isActive,
                Version = existing.Version + 1,
            };

            var updated = await database.CustomerProfiles
                .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.CreditLimit, profile.CreditLimit)
                        .SetProperty(x => x.PaymentTermId, profile.PaymentTermId)
                        .SetProperty(x => x.TaxCode, profile.TaxCode)
                        .SetProperty(x => x.IsActive, profile.IsActive)
                        .SetProperty(x => x.Version, profile.Version),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    "PLATFORM_CONCURRENCY_CONFLICT",
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }
        }

        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.customer-profile.upsert",
                "customer_profile",
                profile.Id,
                entityId,
                before,
                PartnerProfileWrite.CustomerView(profile, paymentTerm)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{profile.Version}\"";
        return Results.Ok(PartnerProfileWrite.CustomerView(profile, paymentTerm));
    }
}

internal static class SupplierProfileGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);

        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        var profile = await PartnerProfileWrite.RequireSupplierProfile(
            database,
            tenantId,
            partnerId,
            legalEntityId,
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{profile.Version}\"";
        return Results.Ok(await PartnerProfileWrite.SupplierView(database, tenantId, profile, cancellationToken));
    }
}

internal static class SupplierProfilePutEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        SupplierProfileWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        if (!partner.IsSupplier)
        {
            throw new Rejection(
                "MASTERDATA_PARTNER_PROFILE_REQUIRED",
                "The partner does not carry the supplier role.",
                new Dictionary<string, string> { ["isSupplier"] = "Set the supplier flag on the partner first." });
        }

        var entityId = PartnerProfileWrite.ResolveLegalEntity(legalEntityId, request.LegalEntityId);
        var paymentTerm = await PartnerProfileWrite.ResolvePaymentTerm(
            database,
            tenantId,
            request.PaymentTermId,
            request.PaymentTermCode,
            cancellationToken);

        var existing = await database.SupplierProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.PartnerId == partnerId && x.LegalEntityId == entityId,
                cancellationToken);

        var isActive = request.IsActive ?? existing?.IsActive ?? true;
        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();
        SupplierProfile profile;
        object? before = null;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (existing is null)
        {
            profile = new SupplierProfile
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PartnerId = partnerId,
                LegalEntityId = entityId,
                PaymentTermId = paymentTerm?.Id,
                IsActive = isActive,
                Version = 1,
            };

            database.SupplierProfiles.Add(profile);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (MasterDataSupport.IsUniqueViolation(exception))
            {
                throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The supplier profile was created concurrently.");
            }
        }
        else
        {
            var expectedVersion = MasterDataSupport.VersionOrCurrent(httpContext.Request, existing.Version);
            before = await PartnerProfileWrite.SupplierView(database, tenantId, existing, cancellationToken);

            profile = existing with
            {
                PaymentTermId = paymentTerm?.Id,
                IsActive = isActive,
                Version = existing.Version + 1,
            };

            var updated = await database.SupplierProfiles
                .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.PaymentTermId, profile.PaymentTermId)
                        .SetProperty(x => x.IsActive, profile.IsActive)
                        .SetProperty(x => x.Version, profile.Version),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    "PLATFORM_CONCURRENCY_CONFLICT",
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }
        }

        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.supplier-profile.upsert",
                "supplier_profile",
                profile.Id,
                entityId,
                before,
                PartnerProfileWrite.SupplierView(profile, paymentTerm)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{profile.Version}\"";
        return Results.Ok(PartnerProfileWrite.SupplierView(profile, paymentTerm));
    }
}

internal static class PartnerProfileWrite
{
    internal static Guid ResolveLegalEntity(Guid? queryValue, Guid? bodyValue)
    {
        if (queryValue is { } query
            && bodyValue is { } body
            && query != body)
        {
            throw new Rejection(
                "MASTERDATA_SETTINGS_SCOPE_INVALID",
                "The legal entity in the query and the body disagree.",
                new Dictionary<string, string> { ["legalEntityId"] = "Use the same legal entity in both places." });
        }

        var entityId = queryValue ?? bodyValue ?? Guid.Empty;

        if (entityId == Guid.Empty)
        {
            throw new Rejection(
                "MASTERDATA_SETTINGS_SCOPE_INVALID",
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
                .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken)
                ?? throw new Rejection(
                    "MASTERDATA_PAYMENT_TERM_UNKNOWN",
                    "The payment terms do not exist in the tenant catalog.",
                    new Dictionary<string, string> { ["paymentTermId"] = id.ToString() });
        }

        if (!string.IsNullOrWhiteSpace(paymentTermCode))
        {
            var code = MasterDataSupport.Code(paymentTermCode, "paymentTermCode");

            var byCode = await database.PaymentTerms
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken)
                ?? throw new Rejection(
                    "MASTERDATA_PAYMENT_TERM_UNKNOWN",
                    "The payment terms do not exist in the tenant catalog.",
                    new Dictionary<string, string> { ["paymentTermCode"] = code });

            if (term is not null && term.Id != byCode.Id)
            {
                throw new Rejection(
                    "MASTERDATA_VALUE_INVALID",
                    "The payment term id and code refer to different terms.",
                    new Dictionary<string, string> { ["paymentTermCode"] = code });
            }

            term = byCode;
        }

        return term;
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
                "MASTERDATA_VALUE_INVALID",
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
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The customer profile does not exist.");
        }

        var matches = await profiles
            .OrderBy(x => x.LegalEntityId)
            .Take(2)
            .ToListAsync(cancellationToken);

        return matches.Count switch
        {
            0 => throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The customer profile does not exist."),
            1 => matches[0],
            _ => throw new Rejection(
                "MASTERDATA_SETTINGS_SCOPE_INVALID",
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
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The supplier profile does not exist.");
        }

        var matches = await profiles
            .OrderBy(x => x.LegalEntityId)
            .Take(2)
            .ToListAsync(cancellationToken);

        return matches.Count switch
        {
            0 => throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The supplier profile does not exist."),
            1 => matches[0],
            _ => throw new Rejection(
                "MASTERDATA_SETTINGS_SCOPE_INVALID",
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
            DateOnly.FromDateTime(DateTime.UtcNow));
}
