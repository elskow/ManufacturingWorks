using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class CustomerInvoiceRequestsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? salesOrderId,
        Guid? deliveryRequestId,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(SalesPermissions.Read, entityId, cancellationToken);
        }
        else
        {
            session.Demand(SalesPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.CustomerInvoiceRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (salesOrderId is { } orderId)
        {
            query = query.Where(x => x.SalesOrderId == orderId);
        }

        if (deliveryRequestId is { } deliveryId)
        {
            query = query.Where(x => x.DeliveryRequestId == deliveryId);
        }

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

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (CustomerInvoiceRequestStatuses.Requested
                or CustomerInvoiceRequestStatuses.Posted
                or CustomerInvoiceRequestStatuses.Failed))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a customer invoice request status.",
                    new Dictionary<string, string> { ["status"] = "requested, posted, or failed." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.CustomerInvoiceRequestLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.CustomerInvoiceRequestId))
                .ToListAsync(cancellationToken);

        var byRequest = lineRows.GroupBy(x => x.CustomerInvoiceRequestId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(row => CustomerInvoiceRequestQueries.View(row, byRequest.GetValueOrDefault(row.Id, [])))
            .ToList();

        return Results.Ok(new PageView<CustomerInvoiceRequestView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateCustomerInvoiceRequestRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IItemCatalog items,
        ICustomerCreditSettings creditSettings,
        ICustomerInvoicing invoicing,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var idempotencyKey = request.IdempotencyKey();

        if (body.SalesOrderId == Guid.Empty || body.DeliveryRequestId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A sales order and a delivery request are required.",
                new Dictionary<string, string>
                {
                    ["salesOrderId"] = "Required.",
                    ["deliveryRequestId"] = "Required.",
                });
        }

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Operation == "customer_invoice_request"
                    && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            var replayRequest = await CustomerInvoiceRequestQueries.FindAsync(
                database,
                tenantId,
                replay.ResourceId,
                cancellationToken);

            if (replayRequest is not null)
            {
                await scopeAuthorizer.Demand(
                    SalesPermissions.DeliveryManage,
                    replayRequest.LegalEntityId,
                    cancellationToken);
            }

            return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                database,
                tenantId,
                replay.ResourceId,
                cancellationToken));
        }

        CustomerInvoicePreparation preparation = null!;
        DeliveryRequest lockedDelivery = null!;
        var businessDate = default(DateOnly);
        bool wasNew = false;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            lockedDelivery = await DeliveryRequestQueries.LockAsync(
                database,
                tenantId,
                body.DeliveryRequestId,
                cancellationToken);

            await scopeAuthorizer.Demand(SalesPermissions.DeliveryManage, lockedDelivery.LegalEntityId, cancellationToken);

            if (lockedDelivery.SalesOrderId != body.SalesOrderId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_ORDER_MISMATCH,
                    "The delivery request does not belong to the sales order.",
                    new Dictionary<string, string> { ["deliveryRequestId"] = lockedDelivery.Id.ToString() });
            }

            if (lockedDelivery.Status != DeliveryRequestStatuses.Confirmed)
            {
                throw new Rejection(
                    RejectionCodes.SALES_DELIVERY_NOT_CONFIRMED,
                    "A customer invoice is requested only for a confirmed delivery.",
                    new Dictionary<string, string> { ["status"] = lockedDelivery.Status });
            }

            var existing = await database.CustomerInvoiceRequests
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.DeliveryRequestId == lockedDelivery.Id,
                    cancellationToken);

            if (existing is not null && existing.Status == CustomerInvoiceRequestStatuses.Posted)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                    database,
                    tenantId,
                    existing.Id,
                    cancellationToken));
            }

            var order = await SalesOrderQueries.LockAsync(
                database,
                tenantId,
                lockedDelivery.SalesOrderId,
                cancellationToken);
            await SalesOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
            var deliveryLines = await DeliveryRequestQueries.LinesAsync(
                database,
                tenantId,
                lockedDelivery.Id,
                cancellationToken);
            var entity = await legalEntities.Get(lockedDelivery.LegalEntityId, cancellationToken);
            businessDate = Format.BusinessDate(entity.TimeZone, now);
            var invoiceDate = lockedDelivery.GoodsIssueDate ?? lockedDelivery.ShipDate;

            preparation = await CustomerInvoiceWorkflow.PrepareAsync(
                items,
                creditSettings,
                tenantId,
                session.UserId,
                now,
                invoiceDate,
                businessDate,
                order,
                lockedDelivery,
                deliveryLines,
                existing,
                null,
                cancellationToken);
            wasNew = existing is null;

            await CustomerInvoiceWorkflow.PersistRequestedAsync(
                database,
                preparation,
                existing is not null,
                cancellationToken);

            database.IdempotencyKeys.Add(new IdempotencyKey
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Operation = "customer_invoice_request",
                Key = idempotencyKey,
                ResourceId = preparation.Request.Id,
                CreatedAt = now,
            });

            try
            {
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                await transaction.RollbackAsync(cancellationToken);

                var concurrent = await database.CustomerInvoiceRequests
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.DeliveryRequestId == lockedDelivery.Id,
                        cancellationToken);

                if (concurrent is null)
                {
                    throw;
                }

                return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                    database,
                    tenantId,
                    concurrent.Id,
                    cancellationToken));
            }
        }

        var attempt = await CustomerInvoiceWorkflow.AttemptAsync(
            invoicing,
            preparation.Request,
            businessDate,
            preparation.Lines,
            lockedDelivery,
            preparation.FailureCode,
            cancellationToken);
        var outcome = await CustomerInvoiceWorkflow.ApplyAsync(
            database,
            tenantId,
            preparation.Request.Id,
            attempt,
            preparation.Lines,
            bumpOrderVersion: true,
            bumpDeliveryVersion: true,
            SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext),
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                outcome.Posted ? "requested" : "failed",
                "CustomerInvoiceRequest",
                preparation.Request.Id,
                lockedDelivery.LegalEntityId,
                null,
                new
                {
                    outcome.Request.InvoiceNumber,
                    outcome.Request.TotalAmount,
                    outcome.Request.Status,
                    outcome.Request.FailureCode,
                    deliveryRequestId = lockedDelivery.Id,
                }),
            cancellationToken);

        var view = await CustomerInvoiceRequestQueries.ViewAsync(
            database,
            tenantId,
            preparation.Request.Id,
            cancellationToken);

        return wasNew
            ? Results.Created($"/api/v1/customer-invoice-requests/{preparation.Request.Id}", view)
            : Results.Ok(view);
    }
}
