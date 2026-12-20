using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record SupplierProfileWriteRequest(
    Guid? LegalEntityId,
    Guid? PaymentTermId,
    string? PaymentTermCode,
    string? PurchasingCurrencyCode,
    Guid? TaxRegistrationId,
    bool? IsActive);

internal static class SupplierProfilePutEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        SupplierProfileWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);

        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        if (!partner.IsSupplier)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PARTNER_PROFILE_REQUIRED,
                "The partner does not carry the supplier role.",
                new Dictionary<string, string> { ["isSupplier"] = "Set the supplier flag on the partner first." });
        }

        PartnerProfileWrite.RequirePartnerActive(partner);

        var entityId = PartnerProfileWrite.ResolveLegalEntity(legalEntityId, request.LegalEntityId);
        var entity = await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            entityId,
            MasterDataPermissions.PartnerManage,
            cancellationToken);
        var paymentTerm = await PartnerProfileWrite.ResolvePaymentTerm(
            database,
            tenantId,
            request.PaymentTermId,
            request.PaymentTermCode,
            cancellationToken);
        var purchasingCurrencyCode = await PartnerProfileWrite.ResolveCurrency(
            database,
            tenantId,
            request.PurchasingCurrencyCode,
            "purchasingCurrencyCode",
            cancellationToken);
        var taxRegistration = await PartnerProfileWrite.ResolveTaxRegistration(
            database,
            tenantId,
            partnerId,
            entity.CountryCode,
            request.TaxRegistrationId,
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
                PurchasingCurrencyCode = purchasingCurrencyCode,
                TaxRegistrationId = taxRegistration?.Id,
                IsActive = isActive,
                Version = 1,
            };

            database.SupplierProfiles.Add(profile);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The supplier profile was created concurrently.");
            }
        }
        else
        {
            var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
            before = await PartnerProfileWrite.SupplierView(database, tenantId, existing, cancellationToken);

            profile = existing with
            {
                PaymentTermId = paymentTerm?.Id,
                PurchasingCurrencyCode = purchasingCurrencyCode,
                TaxRegistrationId = taxRegistration?.Id,
                IsActive = isActive,
                Version = existing.Version + 1,
            };

            var updated = await database.SupplierProfiles
                .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.PaymentTermId, profile.PaymentTermId)
                        .SetProperty(x => x.PurchasingCurrencyCode, profile.PurchasingCurrencyCode)
                        .SetProperty(x => x.TaxRegistrationId, profile.TaxRegistrationId)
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

        MasterDataSupport.EnqueuePartnerUpdated(database, eventId, tenantId, partner, now, null, httpContext.TraceIdentifier);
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

        httpContext.SetVersionHeader(profile.Version);
        return Results.Ok(PartnerProfileWrite.SupplierView(profile, paymentTerm));
    }
}
