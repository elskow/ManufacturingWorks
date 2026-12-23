using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class SalesDocumentEndpoints
{
    internal static async Task<IResult> Quotation(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, quotation.LegalEntityId, cancellationToken);

        var revision = await QuotationQueries.CurrentRevisionAsync(database, tenantId, quotation, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
        var lines = await QuotationQueries.LinesAsync(database, tenantId, revision.Id, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, quotation.LegalEntityId, cancellationToken);
        var customer = await businessPartners.Find(tenantId, quotation.CustomerId, cancellationToken);
        var items = await LoadItemsAsync(itemCatalog, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var html = SalesDocuments.QuotationDocument(quotation, revision, lines, entity, customer, items);

        context.SetVersionHeader(quotation.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    internal static async Task<IResult> SalesOrder(
        Guid salesOrderId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var order = await SalesOrderQueries.FindAsync(database, tenantId, salesOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales order matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, order.LegalEntityId, cancellationToken);

        var lines = await SalesOrderQueries.LinesAsync(database, tenantId, salesOrderId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, order.LegalEntityId, cancellationToken);
        var customer = await businessPartners.Find(tenantId, order.CustomerId, cancellationToken);
        var items = await LoadItemsAsync(itemCatalog, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var html = SalesDocuments.SalesOrderDocument(order, lines, entity, customer, items);

        context.SetVersionHeader(order.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    internal static async Task<IResult> Delivery(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var delivery = await DeliveryRequestQueries.FindAsync(database, tenantId, deliveryRequestId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No delivery request matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, delivery.LegalEntityId, cancellationToken);

        var lines = await DeliveryRequestQueries.LinesAsync(database, tenantId, deliveryRequestId, cancellationToken);
        var order = await SalesOrderQueries.FindAsync(database, tenantId, delivery.SalesOrderId, cancellationToken);
        IReadOnlyList<SalesOrderLine> orderLines = order is null
            ? []
            : await SalesOrderQueries.LinesAsync(database, tenantId, order.Id, cancellationToken);
        var orderLineMap = orderLines.ToDictionary(x => x.Id);
        var entity = await legalEntities.GetForTenant(tenantId, delivery.LegalEntityId, cancellationToken);
        var customer = order is null
            ? null
            : await businessPartners.Find(tenantId, order.CustomerId, cancellationToken);
        var items = await LoadItemsAsync(itemCatalog, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var html = SalesDocuments.DeliveryNote(delivery, lines, order, orderLineMap, entity, customer, items);

        context.SetVersionHeader(delivery.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    internal static async Task<IResult> Return(
        Guid salesReturnId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var salesReturn = await SalesReturnQueries.FindAsync(database, tenantId, salesReturnId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales return matches the identifier.");

        await AuthorizeReadAsync(scopeAuthorizer, session, salesReturn.LegalEntityId, cancellationToken);

        var lines = await SalesReturnQueries.LinesAsync(database, tenantId, salesReturnId, cancellationToken);
        var order = await SalesOrderQueries.FindAsync(database, tenantId, salesReturn.SalesOrderId, cancellationToken);
        var delivery = await DeliveryRequestQueries.FindAsync(database, tenantId, salesReturn.DeliveryRequestId, cancellationToken);
        IReadOnlyList<SalesOrderLine> orderLines = order is null
            ? []
            : await SalesOrderQueries.LinesAsync(database, tenantId, order.Id, cancellationToken);
        IReadOnlyList<DeliveryRequestLine> deliveryLines = delivery is null
            ? []
            : await DeliveryRequestQueries.LinesAsync(database, tenantId, delivery.Id, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, salesReturn.LegalEntityId, cancellationToken);
        var customer = await businessPartners.Find(tenantId, salesReturn.CustomerId, cancellationToken);
        var items = await LoadItemsAsync(itemCatalog, tenantId, lines.Select(x => x.ItemId), cancellationToken);
        var html = SalesDocuments.ReturnNote(
            salesReturn,
            lines,
            order,
            delivery,
            orderLines.ToDictionary(x => x.Id),
            deliveryLines.ToDictionary(x => x.Id),
            entity,
            customer,
            items);

        context.SetVersionHeader(salesReturn.Version);
        return Results.Text(html, "text/html; charset=utf-8");
    }

    private static async Task AuthorizeReadAsync(
        IScopeAuthorizer scopeAuthorizer,
        SessionIdentity session,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        session.Demand(SalesPermissions.Read);

        if (!await scopeAuthorizer.Allows(SalesPermissions.Read, legalEntityId, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No document matches the identifier in the permitted legal-entity scope.");
        }
    }

    private static async Task<IReadOnlyDictionary<Guid, ItemSnapshot>> LoadItemsAsync(
        IItemCatalog itemCatalog,
        Guid tenantId,
        IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToList();
        IReadOnlyList<ItemSnapshot> items = ids.Count == 0
            ? []
            : await itemCatalog.GetMany(tenantId, ids, cancellationToken);

        return items.ToDictionary(x => x.ItemId);
    }
}
