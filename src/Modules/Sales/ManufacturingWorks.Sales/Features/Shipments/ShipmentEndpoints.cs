using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class ShipmentAccess
{
    internal static async Task DemandReadAsync(
        IScopeAuthorizer scopeAuthorizer,
        SessionIdentity session,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        session.Demand(SalesPermissions.Read);

        if (!await scopeAuthorizer.Allows(SalesPermissions.Read, legalEntityId, cancellationToken))
        {
            throw NotFound();
        }
    }

    internal static async Task DemandManageAsync(
        IScopeAuthorizer scopeAuthorizer,
        SessionIdentity session,
        Guid warehouseId,
        CancellationToken cancellationToken)
    {
        session.Demand(SalesPermissions.DeliveryManage);

        try
        {
            await scopeAuthorizer.DemandWarehouse(
                SalesPermissions.DeliveryManage,
                warehouseId,
                cancellationToken);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.PLATFORM_SCOPE_FORBIDDEN)
        {
            throw NotFound();
        }
    }

    internal static Rejection NotFound() =>
        new(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No shipment matches the identifier.");
}

internal static partial class ShipmentEndpoints
{
    private const string CreateOperation = "sales_shipment_create";

    internal static async Task<IResult> List(
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? deliveryRequestId,
        string? status,
        string? carrier,
        string? trackingNumber,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await ShipmentAccess.DemandReadAsync(scopeAuthorizer, session, entityId, cancellationToken);
        }
        else
        {
            session.Demand(SalesPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.Shipments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                SalesPermissions.Read,
                candidateEntityIds,
                cancellationToken);
            query = query.Where(x => allowedEntityIds.Contains(x.LegalEntityId));
        }

        if (deliveryRequestId is { } deliveryId)
        {
            query = query.Where(x => x.DeliveryRequestId == deliveryId);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (!ShipmentStatuses.IsValid(normalized))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a shipment status.",
                    "status",
                    "planned, in_transit, delivered, or cancelled.");
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (!string.IsNullOrWhiteSpace(carrier))
        {
            var pattern = $"%{carrier.Trim()}%";
            query = query.Where(x => EF.Functions.ILike(x.Carrier, pattern));
        }

        if (!string.IsNullOrWhiteSpace(trackingNumber))
        {
            var pattern = $"%{trackingNumber.Trim()}%";
            query = query.Where(x => x.TrackingNumber != null && EF.Functions.ILike(x.TrackingNumber, pattern));
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var views = await ShipmentQueries.ViewsAsync(
            database,
            tenantId,
            rows,
            includeEvents: false,
            cancellationToken);

        return Results.Ok(new PageView<ShipmentView>(
            views,
            Paging.Meta(rows, hasMore, x => x.Id)));
    }

    internal static async Task<IResult> Get(
        Guid shipmentId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var shipment = await ShipmentQueries.FindAsync(database, tenantId, shipmentId, cancellationToken)
            ?? throw ShipmentAccess.NotFound();

        await ShipmentAccess.DemandReadAsync(scopeAuthorizer, session, shipment.LegalEntityId, cancellationToken);

        var view = await ShipmentQueries.ViewAsync(
            database,
            tenantId,
            shipment,
            includeEvents: true,
            cancellationToken);
        context.SetVersionHeader(shipment.Version);
        return Results.Ok(view);
    }
}
