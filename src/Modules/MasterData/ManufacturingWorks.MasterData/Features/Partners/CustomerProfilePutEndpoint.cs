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

internal static class CustomerProfilePutEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        CustomerProfileWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_PROFILE_REQUIRED,
                "The partner does not carry the customer role.",
                new Dictionary<string, string> { ["isCustomer"] = "Set the customer flag on the partner first." });
        }

        var entityId = PartnerProfileWrite.ResolveLegalEntity(legalEntityId, request.LegalEntityId);
        await MasterDataSupport.RequireLegalEntity(legalEntities, tenantId, entityId, cancellationToken);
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
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The customer profile was created concurrently.");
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
                    RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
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

        httpContext.SetVersionHeader(profile.Version);
        return Results.Ok(PartnerProfileWrite.CustomerView(profile, paymentTerm));
    }
}
