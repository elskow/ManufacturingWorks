using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Sales;

internal static partial class OrderLifecycleEndpoints
{
    internal static async Task<IResult> Confirm(
        Guid salesOrderId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IItemCatalog items,
        ICreditExposureReader creditExposure,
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
        var body = await SalesRequest.OptionalBodyAsync<ConfirmSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status != SalesOrderStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                $"A sales order in {order.Status} cannot be confirmed.",
                "status",
                order.Status);
        }

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);

        if (order.SourceQuotationId is { } quotationId)
        {
            var quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");

            if (quotation.Status != QuotationStatuses.Accepted)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUOTATION_NOT_ACCEPTED,
                    "The source quotation was not accepted.",
                    "sourceQuotationId",
                    quotationId.ToString());
            }

            var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);

            if (Format.BusinessDate(entity.TimeZone, now) > quotation.ValidityEndDate)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUOTATION_EXPIRED,
                    "The source quotation passed its validity end date.",
                    "validityEndDate",
                    quotation.ValidityEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
        }

        await SalesPartners.EnsureCustomerAsync(
            partners,
            customerCreditSettings,
            tenantId,
            order.CustomerId,
            order.LegalEntityId,
            cancellationToken);

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var field = $"lines[{index}]";
            var item = await SalesItems.EnsureSellableAsync(items, tenantId, line.ItemId, order.LegalEntityId, cancellationToken);
            SalesItems.EnsureTrackingShape(
                item,
                line.OrderedQuantity,
                line.LotId,
                line.SerialId,
                field);
            await SalesOrderLineValidation.EnsureWarehouseAsync(
                warehouses,
                scopeAuthorizer,
                SalesPermissions.OrderManage,
                tenantId,
                order.LegalEntityId,
                line.WarehouseId,
                line.StorageLocationId,
                field,
                cancellationToken);
            await SalesOrderLineValidation.EnsureLotAsync(
                lotContexts,
                order.LegalEntityId,
                line.ItemId,
                line.LotId,
                field,
                cancellationToken);
        }

        var exposure = await CreditCheck.RequireAsync(
            creditExposure,
            tenantId,
            order.CustomerId,
            order.LegalEntityId,
            cancellationToken);

        var observedExposure = Amounts.RoundMoney(exposure.Exposure);
        var projectedExposure = Amounts.RoundMoney(observedExposure + order.TotalAmount);
        var creditBlocked = exposure.CustomerInactive || projectedExposure > exposure.CreditLimit;

        var overrideActorId = (Guid?)null;
        var overrideReason = (string?)null;

        if (creditBlocked)
        {
            var canCreditOverride = await scopeAuthorizer.Allows(SalesPermissions.CreditOverride, order.LegalEntityId, cancellationToken);

            if (canCreditOverride
                && session.UserId == order.CreatedBy
                && !string.IsNullOrWhiteSpace(body?.OverrideReason))
            {
                throw new Rejection(
                    RejectionCodes.SALES_CREDIT_OVERRIDE_FORBIDDEN,
                    "The order creator cannot approve a credit limit override.",
                    new Dictionary<string, string>
                    {
                        ["overrideReason"] = "A different user must approve the override.",
                        ["createdBy"] = order.CreatedBy.ToString()
                    });
            }

            var reason = canCreditOverride
                ? Format.Text(body?.OverrideReason, "overrideReason", 500, false)
                : "";

            if (reason.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.SALES_CREDIT_BLOCKED,
                    exposure.CustomerInactive
                        ? "The customer profile is inactive for the legal entity."
                        : "The order would exceed the credit limit for the legal entity.",
                    new Dictionary<string, string>
                    {
                        ["exposure"] = projectedExposure.ToString("0.0000", CultureInfo.InvariantCulture),
                        ["creditLimit"] = exposure.CreditLimit.ToString("0.0000", CultureInfo.InvariantCulture),
                        ["customerInactive"] = exposure.CustomerInactive ? "true" : "false"
                    });
            }

            overrideReason = reason;
            overrideActorId = session.UserId;
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = SalesOrderStatuses.Confirmed,
            CreditExposure = observedExposure,
            CreditLimit = exposure.CreditLimit,
            CreditDecision = creditBlocked ? "blocked" : "approved",
            CreditObservedAt = now,
            CreditOverrideActorId = overrideActorId,
            CreditOverrideReason = overrideReason,
            ConfirmedAt = now,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        SalesOutbox.Publish(
            database,
            tenantId,
            "SalesOrderConfirmed",
            eventId => new
            {
                eventId,
                tenantId,
                occurredAt = now,
                salesOrderId = order.Id,
                order.DocumentNumber,
                order.LegalEntityId,
                order.CustomerId,
                order.CustomerPurchaseOrderNumber,
                order.CustomerPurchaseOrderDate,
                confirmedAt = now,
                order.Currency,
                order.TotalAmount,
                credit = new
                {
                    exposure = observedExposure,
                    projectedExposure,
                    creditLimit = exposure.CreditLimit,
                    decision = updated.CreditDecision,
                    observedAt = now,
                    overrideActorId,
                    overrideReason
                },
                lines = lines.Select(x => new
                {
                    x.SourceQuotationLineId,
                    x.ItemId,
                    quantity = x.OrderedQuantity,
                    x.LotId,
                    x.SerialId,
                    x.Uom,
                    x.RequiredDate,
                    x.UnitPrice,
                    x.Currency
                })
            },
            now,
            SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "confirmed",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    credit = updated.CreditDecision,
                    overrideActorId,
                    overrideReason
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, lines));
    }
}
