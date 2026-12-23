using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class SalesReturnsEndpoints
{
    internal static async Task<IResult> Cancel(
        Guid salesReturnId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILotContextReader lotContexts,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<CancelSalesReturnRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var salesReturn = await SalesReturnQueries.LockAsync(database, tenantId, salesReturnId, cancellationToken);
        var lines = await SalesReturnQueries.LockLinesAsync(
            database,
            tenantId,
            salesReturnId,
            cancellationToken);
        var warehouseIds = lines.Select(x => x.WarehouseId).Distinct().ToList();

        if (warehouseIds.Count == 0)
        {
            await scopeAuthorizer.Demand(SalesPermissions.ReturnManage, salesReturn.LegalEntityId, cancellationToken);
        }
        else
        {
            foreach (var warehouseId in warehouseIds)
            {
                await scopeAuthorizer.DemandWarehouse(SalesPermissions.ReturnManage, warehouseId, cancellationToken);
            }
        }

        request.RequireVersion(salesReturn.Version);

        if (salesReturn.Status == SalesReturnStatuses.Cancelled)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(salesReturn.Version);
            return Results.Ok(await SalesReturnQueries.ViewWithContextsAsync(
                salesReturn,
                lines,
                lotContexts,
                cancellationToken));
        }

        if (salesReturn.Status is not (SalesReturnStatuses.Draft or SalesReturnStatuses.Authorized))
        {
            throw new Rejection(
                RejectionCodes.SALES_RETURN_TRANSITION_INVALID,
                $"A sales return in {salesReturn.Status} cannot be cancelled.",
                new Dictionary<string, string> { ["status"] = salesReturn.Status });
        }

        if (salesReturn.StockPostingId is not null || salesReturn.CreditNoteId is not null)
        {
            throw new Rejection(
                RejectionCodes.SALES_RETURN_POSTED,
                "A posted sales return cannot be cancelled; reverse the stock receipt and credit note through their owning modules.",
                new Dictionary<string, string> { ["status"] = salesReturn.Status });
        }

        if (salesReturn.AuthorizedAt is not null)
        {
            var orderLines = await SalesOrderQueries.LockLinesAsync(
                database,
                tenantId,
                salesReturn.SalesOrderId,
                cancellationToken);

            foreach (var group in lines.GroupBy(x => x.SalesOrderLineId))
            {
                var orderLine = orderLines.FirstOrDefault(x => x.Id == group.Key);

                if (orderLine is null)
                {
                    continue;
                }

                var returnedQuantity = Amounts.RoundQuantity(group.Sum(x => x.Quantity));
                var updatedLine = orderLine with
                {
                    ReturnedQuantity = Math.Max(
                        0m,
                        Amounts.RoundQuantity(orderLine.ReturnedQuantity - returnedQuantity)),
                };

                database.Entry(orderLine).CurrentValues.SetValues(updatedLine);
            }
        }

        var reason = Format.Text(body?.Reason, "reason", 500, false);
        var updated = salesReturn with
        {
            Version = salesReturn.Version + 1,
            Status = SalesReturnStatuses.Cancelled,
            CancelledAt = now,
            CancellationReason = reason.Length == 0 ? null : reason,
            UpdatedAt = now,
        };

        database.Entry(salesReturn).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesReturnCancelled",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesReturnId = salesReturn.Id,
                    salesReturn.DocumentNumber,
                    salesReturn.SalesOrderId,
                    salesReturn.DeliveryRequestId,
                    salesReturn.LegalEntityId,
                    salesReturn.CustomerId,
                    reason = updated.CancellationReason,
                    actorUserId = session.UserId,
                    cancelledAt = now,
                    lines = lines.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.DeliveryRequestLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.LotId,
                        x.SerialId,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "SalesReturn",
                salesReturn.Id,
                salesReturn.LegalEntityId,
                new { status = salesReturn.Status, salesReturn.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    reason = updated.CancellationReason,
                    cancelledAt = now,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await SalesReturnQueries.ViewWithContextsAsync(
            updated,
            lines,
            lotContexts,
            cancellationToken));
    }
}
