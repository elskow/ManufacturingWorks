using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal sealed record UomConversionWriteRequest(string? FromUom, string? ToUom, string? Factor, Guid? ItemId);
internal static class UomConversionsCreateEndpoint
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

        var exists = await database.ItemUomConversions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.ItemId == resolved.Item.Id && x.UomCode == resolved.AlternateUom,
                cancellationToken);

        if (exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_DUPLICATE,
                $"Item {resolved.Item.Code} already has a conversion for unit {resolved.AlternateUom}.",
                new Dictionary<string, string> { ["toUom"] = resolved.AlternateUom });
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

        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.ItemUomConversions.Add(conversion);
        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "UomConversionChanged",
            UomConversionWrite.Event(eventId, tenantId, conversion, resolved.Item.Code, resolved.BaseUom, false),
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

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(conversion.Version);
        return Results.Created(
            $"/api/v1/uoms/{resolved.BaseUom}/conversions",
            MasterDataSupport.ConversionView(conversion, resolved.BaseUom));
    }
}
