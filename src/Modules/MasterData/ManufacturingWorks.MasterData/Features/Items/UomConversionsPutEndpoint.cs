using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class UomConversionsPutEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        UomConversionWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);

        var resolved = await UomConversionWrite.Resolve(
            database,
            tenantId,
            uomCode,
            request,
            cancellationToken);

        var existing = await database.ItemUomConversions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == resolved.Item.Id && x.UomCode == resolved.AlternateUom,
                cancellationToken);

        var now = DateTimeOffset.UtcNow;

        if (existing is not null)
        {
            var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);

            if (existing.Factor == resolved.Factor)
            {
                httpContext.SetVersionHeader(existing.Version);
                return Results.Ok(MasterDataSupport.ConversionView(existing, resolved.BaseUom));
            }

            var after = existing with
            {
                Factor = resolved.Factor,
                Version = existing.Version + 1,
            };

            var eventId = Guid.NewGuid();

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            var updated = await database.ItemUomConversions
                    .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Factor, after.Factor)
                        .SetProperty(x => x.Version, after.Version),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }

            MasterDataSupport.Enqueue(
                database,
                eventId,
                tenantId,
                "UomConversionChanged",
                UomConversionWrite.Event(eventId, tenantId, after, resolved.Item.Code, resolved.BaseUom, false),
                now,
                httpContext.TraceIdentifier);

            await database.SaveChangesAsync(cancellationToken);
            await auditTrail.Append(
                new AuditEntry(
                    "item.conversion.update",
                    "item_uom_conversion",
                    existing.Id,
                    Guid.Empty,
                    MasterDataSupport.ConversionView(existing, resolved.BaseUom),
                    MasterDataSupport.ConversionView(after, resolved.BaseUom)),
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            httpContext.SetVersionHeader(after.Version);
            return Results.Ok(MasterDataSupport.ConversionView(after, resolved.BaseUom));
        }

        var conversion = new ItemUomConversion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ItemId = resolved.Item.Id,
            UomCode = resolved.AlternateUom,
            Factor = resolved.Factor,
            Version = 1,
        };

        var createdEventId = Guid.NewGuid();

        await using var createTransaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.ItemUomConversions.Add(conversion);
        MasterDataSupport.Enqueue(
            database,
            createdEventId,
            tenantId,
            "UomConversionChanged",
            UomConversionWrite.Event(createdEventId, tenantId, conversion, resolved.Item.Code, resolved.BaseUom, false),
            now,
            httpContext.TraceIdentifier);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_DUPLICATE,
                $"Item {resolved.Item.Code} already has a conversion for unit {resolved.AlternateUom}.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "item.conversion.create",
                "item_uom_conversion",
                conversion.Id,
                Guid.Empty,
                null,
                MasterDataSupport.ConversionView(conversion, resolved.BaseUom)),
            cancellationToken);

        await createTransaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(conversion.Version);
        return Results.Ok(MasterDataSupport.ConversionView(conversion, resolved.BaseUom));
    }
}
