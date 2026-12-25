using System.Security.Claims;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static partial class MaterialPlanningEndpoints
{
    internal static async Task<IResult> RetryPurchaseSuggestions(
        Guid materialPlanId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IPurchaseRequisitionSuggester purchaseSuggester,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var plan = await MaterialPlanQueries.FindAsync(database, tenantId, materialPlanId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material plan matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.PlanningRun, plan.LegalEntityId, cancellationToken);

        var plannedOrders = await PlannedOrderQueries.ListAsync(database, tenantId, materialPlanId, cancellationToken);
        var purchaseOrders = plannedOrders
            .Where(order => order.Action == MaterialPlanActions.Purchase
                && order.Status == PlannedOrderStatuses.Planned)
            .ToList();

        if (purchaseOrders.Count == 0)
        {
            if (!string.Equals(plan.PurchaseSuggestionStatus, PurchaseSuggestionStatuses.Completed, StringComparison.Ordinal))
            {
                plan = await UpdateSuggestionOutcomeAsync(
                    database,
                    tenantId,
                    plan,
                    PurchaseSuggestionStatuses.Completed,
                    null,
                    null,
                    cancellationToken);
            }

            return Results.Ok(await MaterialPlanQueries.ViewAsync(database, tenantId, materialPlanId, cancellationToken));
        }

        var suggestionRequest = BuildSuggestionRequest(
            tenantId,
            plan.LegalEntityId,
            session.UserId,
            plan,
            purchaseOrders);
        var status = PurchaseSuggestionStatuses.Completed;
        string? failureCode = null;
        string? failureMessage = null;

        try
        {
            await purchaseSuggester.Suggest(suggestionRequest, cancellationToken);
        }
        catch (Rejection rejection)
        {
            status = PurchaseSuggestionStatuses.Failed;
            failureCode = Truncate(rejection.Code, 64);
            failureMessage = Truncate(rejection.Message, 500);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            status = PurchaseSuggestionStatuses.Failed;
            failureCode = PurchaseSuggestionStatuses.UnavailableCode;
            failureMessage = "Procurement did not accept the purchase suggestion.";
        }

        plan = await UpdateSuggestionOutcomeAsync(
            database,
            tenantId,
            plan,
            status,
            failureCode,
            failureMessage,
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry("purchase_suggestions_retried", "MaterialPlan", plan.Id, plan.LegalEntityId, null, new
            {
                plan.PurchaseSuggestionStatus,
                plan.PurchaseSuggestionFailureCode,
                suggestionCount = purchaseOrders.Count
            }),
            cancellationToken);

        return Results.Ok(await MaterialPlanQueries.ViewAsync(database, tenantId, materialPlanId, cancellationToken));
    }

    private static PurchaseSuggestionRequest BuildSuggestionRequest(
        Guid tenantId,
        Guid legalEntityId,
        Guid requestedByUserId,
        MaterialPlan plan,
        IReadOnlyCollection<PlannedOrder> purchaseOrders) =>
        new(
            tenantId,
            legalEntityId,
            requestedByUserId,
            plan.Id,
            plan.RunKey,
            purchaseOrders
                .OrderBy(order => order.NeedDate)
                .ThenBy(order => order.ItemId)
                .ThenBy(order => order.Id)
                .Select(order => new PlannedPurchaseSuggestion(
                    order.Id,
                    order.ItemId,
                    order.Quantity,
                    order.Uom,
                    order.NeedDate,
                    order.PeggedDemandDocument,
                    PurchaseSuggestionKey(plan.Id, order.Id)))
                .ToList());

    private static string PurchaseSuggestionKey(Guid planId, Guid plannedOrderId) =>
        $"mrp:{planId:N}:{plannedOrderId:N}";

    private static async Task<MaterialPlan> UpdateSuggestionOutcomeAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        MaterialPlan plan,
        string status,
        string? failureCode,
        string? failureMessage,
        CancellationToken cancellationToken)
    {
        var updated = plan with
        {
            PurchaseSuggestionStatus = status,
            PurchaseSuggestionFailureCode = failureCode,
            PurchaseSuggestionFailureMessage = failureMessage
        };
        var tracked = await database.MaterialPlans
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == plan.Id, cancellationToken);

        if (tracked is not null)
        {
            database.Entry(tracked).CurrentValues.SetValues(updated);
            await database.SaveChangesAsync(cancellationToken);
        }

        return updated;
    }
}
