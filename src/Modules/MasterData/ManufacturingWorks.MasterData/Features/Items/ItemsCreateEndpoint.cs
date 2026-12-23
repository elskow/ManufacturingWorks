using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal sealed record ItemCreateRequest(
    string? Code,
    string? Name,
    string? Description,
    string? ItemType,
    string? BaseUom,
    Guid? CategoryId,
    string? TrackingPolicy,
    bool? ExpiryRequired,
    int? ShelfLifeDays);

internal static class ItemsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        ItemCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var now = DateTimeOffset.UtcNow;
        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name, 200);
        var description = MasterDataSupport.Description(request.Description);
        var itemType = MasterDataSupport.ItemType(request.ItemType);
        var baseUom = MasterDataSupport.Code(request.BaseUom, "baseUom");
        ItemCategory? category = null;

        if (request.CategoryId is { } categoryId)
        {
            category = await MasterDataSupport.RequireCategory(database, tenantId, categoryId, cancellationToken);
        }

        var trackingPolicy = MasterDataSupport.TrackingPolicy(
            request.TrackingPolicy ?? category?.DefaultTrackingPolicy ?? TrackingPolicies.None);
        var expiryRequired = request.ExpiryRequired ?? false;
        var shelfLifeDays = MasterDataSupport.ShelfLifeDays(request.ShelfLifeDays);

        if (expiryRequired && trackingPolicy != TrackingPolicies.Lot)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TRACKING_POLICY_INVALID,
                "Required expiry needs lot tracking.",
                new Dictionary<string, string> { ["expiryRequired"] = "Only valid with lot tracking." });
        }

        await MasterDataSupport.RequireUom(database, tenantId, baseUom, cancellationToken);

        var item = new Item
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            Description = description,
            ItemType = itemType,
            BaseUomCode = baseUom,
            CategoryId = request.CategoryId,
            LotTracked = trackingPolicy == TrackingPolicies.Lot,
            SerialTracked = trackingPolicy == TrackingPolicies.Serial,
            ExpiryRequired = expiryRequired,
            ShelfLifeDays = shelfLifeDays,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Items.Add(item);
        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "ItemCreated",
            MasterDataSupport.ItemEvent(eventId, tenantId, item),
            now,
            httpContext.TraceIdentifier);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry("item.create", "item", item.Id, Guid.Empty, null, MasterDataSupport.View(item)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(item.Version);
        return Results.Created($"/api/v1/items/{item.Id}", MasterDataSupport.View(item));
    }
}
