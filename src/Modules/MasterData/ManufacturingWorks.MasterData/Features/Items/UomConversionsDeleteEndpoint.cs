using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class UomConversionsDeleteEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        Guid? itemId,
        string? toUom,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);

        var baseUom = MasterDataSupport.Code(uomCode, "uomCode");
        var alternateUom = MasterDataSupport.Code(toUom, "toUom");

        if (itemId is not { } id)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND,
                "An item is required to remove a conversion.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        await UomConversionWrite.RequireBaseUom(database, tenantId, baseUom, cancellationToken);

        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND, "The item does not exist.");

        if (item.BaseUomCode != baseUom || alternateUom == baseUom)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED,
                "The conversion is not anchored on the item base unit.");
        }

        var conversion = await database.ItemUomConversions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == id && x.UomCode == alternateUom,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND,
                $"Item {item.Code} has no conversion for unit {alternateUom}.");

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, conversion.Version);
        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var deleted = await database.ItemUomConversions
            .Where(x => x.Id == conversion.Id && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted == 0)
        {
            throw new Rejection(RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND, "The conversion no longer exists.");
        }

        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "UomConversionChanged",
            UomConversionWrite.Event(eventId, tenantId, conversion, item.Code, baseUom, true),
            now,
            httpContext.TraceIdentifier);

        await database.SaveChangesAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "item.conversion.delete",
                "item_uom_conversion",
                conversion.Id,
                Guid.Empty,
                MasterDataSupport.ConversionView(conversion, baseUom),
                null),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.NoContent();
    }
}
