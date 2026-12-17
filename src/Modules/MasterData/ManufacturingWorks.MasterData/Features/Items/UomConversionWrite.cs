using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class UomConversionWrite
{
    internal sealed record Resolved(Item Item, string BaseUom, string AlternateUom, decimal Factor);

    internal static async Task<Resolved> Resolve(
        MasterDataDbContext database,
        Guid tenantId,
        string uomCode,
        UomConversionWriteRequest request,
        CancellationToken cancellationToken)
    {
        var baseUom = MasterDataSupport.Code(uomCode, "uomCode");
        await RequireBaseUom(database, tenantId, baseUom, cancellationToken);

        if (request.ItemId is not { } itemId)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND,
                "An item is required for a conversion.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND, "The item does not exist.");

        var fromUom = string.IsNullOrWhiteSpace(request.FromUom)
            ? baseUom
            : MasterDataSupport.Code(request.FromUom, "fromUom");
        var toUom = MasterDataSupport.Code(request.ToUom, "toUom");
        var factor = MasterDataSupport.Factor(request.Factor);

        if (fromUom == toUom)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED,
                "A conversion needs two different units.");
        }

        if (item.BaseUomCode != baseUom)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED,
                "The conversion is not anchored on the item base unit.");
        }

        string alternateUom;
        decimal storedFactor;

        if (fromUom == baseUom)
        {
            alternateUom = toUom;
            storedFactor = factor;
        }
        else if (toUom == baseUom)
        {
            alternateUom = fromUom;
            storedFactor = MasterDataSupport.Invert(factor);
        }
        else
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED,
                "A conversion is only possible between the item base unit and one alternate unit.");
        }

        if (alternateUom == baseUom)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED,
                "A conversion needs one alternate unit.");
        }

        var baseUnits = Math.Round(10m / storedFactor, 8, MidpointRounding.AwayFromZero);
        var roundTrip = Math.Round(baseUnits * storedFactor, 8, MidpointRounding.AwayFromZero);

        if (Math.Abs(roundTrip - 10m) > 0.000001m)
        {
            throw new Rejection(
                MasterDataRejections.ConversionRoundtripMismatch,
                "The conversion factor does not round-trip within 0.000001.",
                new Dictionary<string, string> { ["factor"] = "Choose a factor that converts 10 alternate units back to within 0.000001." });
        }

        await MasterDataSupport.RequireUom(database, tenantId, alternateUom, cancellationToken);

        return new Resolved(item, baseUom, alternateUom, storedFactor);
    }

    internal static UomConversionEventPayload Event(
        Guid eventId,
        Guid tenantId,
        ItemUomConversion conversion,
        string itemCode,
        string baseUom,
        bool deleted) => new(
        eventId,
        tenantId,
        conversion.Id,
        conversion.ItemId,
        itemCode,
        baseUom,
        conversion.UomCode,
        conversion.Factor,
        deleted);

    internal static async Task RequireBaseUom(
        MasterDataDbContext database,
        Guid tenantId,
        string baseUom,
        CancellationToken cancellationToken)
    {
        var exists = await database.Uoms
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == baseUom && x.IsActive, cancellationToken);

        if (!exists)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The unit of measure does not exist.");
        }
    }
}
