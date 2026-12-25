using ManufacturingWorks.Contracts.Inventory;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class TrackingDirectory(InventoryDbContext database, IHttpContextAccessor accessor) : ITrackingDirectory
{
    public async Task<LotReference> ResolveLot(
        Guid itemId,
        string code,
        DateTimeOffset? expiresAt,
        bool create,
        CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        var normalized = InventoryItems.LotCode(code);
        var lot = await InventoryTracking.ResolveLotAsync(
            database,
            session.RequiredTenantId,
            itemId,
            normalized,
            expiresAt,
            create,
            DateTimeOffset.UtcNow,
            cancellationToken);

        return new LotReference(lot.Id, lot.ItemId, lot.Code, lot.ExpiresAt);
    }

    public async Task<SerialReference> ResolveSerial(
        Guid itemId,
        string code,
        Guid? lotId,
        bool create,
        CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        var normalized = InventoryItems.SerialCode(code);
        var serial = await InventoryTracking.ResolveSerialAsync(
            database,
            session.RequiredTenantId,
            itemId,
            normalized,
            lotId,
            create,
            DateTimeOffset.UtcNow,
            cancellationToken);

        return new SerialReference(serial.Id, serial.ItemId, serial.Code, serial.LotId);
    }

    public async Task<LotReference?> FindLot(Guid lotId, CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        var lot = await database.Lots
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == lotId,
                cancellationToken);

        return lot is null ? null : new LotReference(lot.Id, lot.ItemId, lot.Code, lot.ExpiresAt);
    }

    public async Task<SerialReference?> FindSerial(Guid serialId, CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        var serial = await database.SerialNumbers
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == serialId,
                cancellationToken);

        return serial is null ? null : new SerialReference(serial.Id, serial.ItemId, serial.Code, serial.LotId);
    }

    public async Task<IReadOnlyDictionary<Guid, LotReference>> FindLots(
        IReadOnlyList<Guid> lotIds,
        CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        if (lotIds.Count == 0)
        {
            return new Dictionary<Guid, LotReference>();
        }

        var lots = await database.Lots
            .AsNoTracking()
            .Where(x => x.TenantId == session.RequiredTenantId && lotIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return lots.ToDictionary(x => x.Id, x => new LotReference(x.Id, x.ItemId, x.Code, x.ExpiresAt));
    }

    public async Task<IReadOnlyDictionary<Guid, SerialReference>> FindSerials(
        IReadOnlyList<Guid> serialIds,
        CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        if (serialIds.Count == 0)
        {
            return new Dictionary<Guid, SerialReference>();
        }

        var serials = await database.SerialNumbers
            .AsNoTracking()
            .Where(x => x.TenantId == session.RequiredTenantId && serialIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return serials.ToDictionary(x => x.Id, x => new SerialReference(x.Id, x.ItemId, x.Code, x.LotId));
    }
}
