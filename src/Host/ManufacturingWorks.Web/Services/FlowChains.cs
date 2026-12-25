using System.Globalization;

namespace ManufacturingWorks.Web.Services;

public sealed record ChainStep(string Key, string Label, string Effect, IReadOnlyList<string> Permissions);

public sealed record ChainPlan(
    string Title,
    string Summary,
    string ConfirmLabel,
    IReadOnlyList<ChainStep> Steps,
    IReadOnlyList<string> Permissions);

public enum ChainStepState
{
    Pending,
    Running,
    Done,
    Skipped,
    Failed
}

public sealed record ChainStepResult(string Key, ChainStepState State, string? Detail);

public sealed record ChainResult(bool Ok, string Summary, ApiProblem? Problem, IReadOnlyList<ChainStepResult> Progress);

public sealed record StockSource(Guid? LotId, Guid WarehouseId, Guid StorageLocationId);

public sealed partial class FlowChains(ApiClient api, SessionStore session)
{
    private const string ConfirmKey = "confirm";
    private const string ReserveKey = "reserve";
    private const string DeliverKey = "deliver";
    private const string InvoiceKey = "invoice";
    private const string IssueKey = "issue";
    private const string ReceiveKey = "receive";
    private const string QualityKey = "quality";
    private const string CloseKey = "close";
    private const string ReleaseKey = "release";
    private const string MaterialKey = "material";
    private const string OperationKey = "operations";
    private const string OutputKey = "output";
    private const string CompleteKey = "complete";
    private const string PaymentKey = "payment";

    private const string StorageLocation = "storageLocationId";
    public bool CanManageSalesOrders => session.HasPermission("sales.order.manage");

    public bool CanDeliverSalesOrders => session.HasPermission("sales.delivery.manage");

    public bool CanManagePurchaseOrders => session.HasPermission("procurement.order.manage");

    public bool CanApprovePurchaseOrders => session.HasPermission("procurement.order.approve");

    public bool CanIssuePurchaseOrders => session.HasPermission("procurement.order.approve");

    public bool CanReceivePurchaseOrders => session.HasPermission("procurement.receipt.post");

    public bool CanClosePurchaseOrders => session.HasPermission("procurement.order.approve");

    public bool CanCancelPurchaseOrders => session.HasPermission("procurement.order.manage");

    public bool CanManageProductionOrders => session.HasPermission("manufacturing.order.manage");

    public bool CanReleaseProductionOrders => session.HasPermission("manufacturing.order.release");

    public bool CanCompleteProductionOrders => session.HasPermission("manufacturing.order.complete");

    public bool CanCloseProductionOrders => session.HasPermission("manufacturing.order.close");

    public bool CanCancelProductionOrders => session.HasPermission("manufacturing.order.cancel");

    public bool CanRun(ChainPlan plan)
    {
        return plan.Permissions.All(session.HasPermission);
    }

    private static IReadOnlyList<string> PermissionsOf(IReadOnlyList<ChainStep> steps)
    {
        return steps.SelectMany(step => step.Permissions).Distinct(StringComparer.Ordinal).ToArray();
    }

    public async Task<Guid?> DefaultLocationAsync(Guid warehouseId, CancellationToken cancellationToken)
    {
        var locations =
            await api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations", cancellationToken);

        if (!locations.Ok || locations.Value is null) return null;

        return locations.Value.FirstOrDefault(location => location.IsDefault)?.Id
               ?? locations.Value
                   .FirstOrDefault(location => string.Equals(location.Status, "active", StringComparison.Ordinal))?.Id;
    }

    public async Task<StockSource?> AvailableStockAsync(
        Guid legalEntityId,
        Guid itemId,
        decimal quantity,
        bool requiresLot,
        CancellationToken cancellationToken)
    {
        var balances = await LoadStockBalancesAsync(legalEntityId, [itemId], cancellationToken);

        return SelectAvailableStock(balances, itemId, quantity, requiresLot);
    }

    private async Task<(Guid WarehouseId, Guid LocationId)?> EntityWarehouseAsync(Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var warehouses = await api.GetAllAsync<Warehouse>("warehouses", cancellationToken);

        if (!warehouses.Ok || warehouses.Value is null) return null;

        foreach (var warehouse in warehouses.Value
                     .Where(candidate => candidate.LegalEntityId == legalEntityId)
                     .Where(candidate => string.Equals(candidate.Status, "active", StringComparison.Ordinal))
                     .OrderBy(candidate => candidate.Code, StringComparer.Ordinal))
        {
            if (warehouse.DefaultStorageLocationId is { } locationId) return (warehouse.Id, locationId);

            if (await DefaultLocationAsync(warehouse.Id, cancellationToken) is { } resolved)
                return (warehouse.Id, resolved);
        }

        return null;
    }

    private async Task<IReadOnlyList<Guid>> HeldItemsAsync(Guid legalEntityId, IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var needed = itemIds.Distinct().ToArray();

        if (needed.Length == 0) return [];

        var neededSet = needed.ToHashSet();
        var balances = await LoadStockBalancesAsync(legalEntityId, neededSet, cancellationToken);
        var heldSet = balances
            .Where(balance => neededSet.Contains(balance.ItemId)
                              && string.Equals(balance.StockStatus, "quality_hold", StringComparison.Ordinal)
                              && balance.Quantity.Amount > 0)
            .Select(balance => balance.ItemId)
            .ToHashSet();

        return needed.Where(heldSet.Contains).ToList();
    }

    private async Task<DateOnly> TodayAsync(Guid legalEntityId, CancellationToken cancellationToken)
    {
        var entities = await api.GetAllAsync<LegalEntity>("legal-entities", cancellationToken);

        if (!entities.Ok || entities.Value is null) return DateOnly.FromDateTime(DateTime.UtcNow);

        var timeZone = entities.Value.FirstOrDefault(entity => entity.Id == legalEntityId)?.TimeZone;

        if (string.IsNullOrWhiteSpace(timeZone)) return DateOnly.FromDateTime(DateTime.UtcNow);

        try
        {
            return DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZone))
                    .DateTime);
        }
        catch (TimeZoneNotFoundException)
        {
            return DateOnly.FromDateTime(DateTime.UtcNow);
        }
        catch (InvalidTimeZoneException)
        {
            return DateOnly.FromDateTime(DateTime.UtcNow);
        }
    }

    private async Task<Dictionary<Guid, Item>> LoadItemsAsync(CancellationToken cancellationToken)
    {
        var items = await api.GetAllAsync<Item>("items", cancellationToken);

        return items.Ok && items.Value is not null
            ? items.Value.ToDictionary(item => item.Id)
            : [];
    }

    private static string ItemName(IReadOnlyDictionary<Guid, Item> itemsById, Guid itemId)
    {
        return itemsById.TryGetValue(itemId, out var item) ? item.Name : UiText.T("the received item");
    }

    private async Task<IReadOnlyList<StockBalanceRow>> LoadStockBalancesAsync(
        Guid legalEntityId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0) return [];

        var path = itemIds.Count == 1
            ? $"stock-balances?legalEntityId={legalEntityId}&itemId={itemIds.First()}"
            : $"stock-balances?legalEntityId={legalEntityId}";
        var balances = await api.GetAllAsync<StockBalanceRow>(path, cancellationToken);

        return balances.Ok && balances.Value is not null ? balances.Value : [];
    }

    private static StockSource? SelectAvailableStock(
        IEnumerable<StockBalanceRow> balances,
        Guid itemId,
        decimal quantity,
        bool requiresLot)
    {
        var candidate = balances
            .Where(balance => balance.ItemId == itemId)
            .Where(balance => string.Equals(balance.StockStatus, "available", StringComparison.Ordinal))
            .Where(balance => balance.Quantity.Amount >= quantity)
            .Where(balance => !requiresLot || balance.LotId is not null)
            .OrderByDescending(balance => balance.Quantity.Amount)
            .FirstOrDefault();

        return candidate is null
            ? null
            : new StockSource(candidate.LotId, candidate.WarehouseId, candidate.StorageLocationId);
    }

    private async Task<(T? Value, ApiProblem? Problem)> ReadAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        var result = await api.GetAsync<T>(path, cancellationToken);

        return result.Ok && result.Value is not null
            ? (result.Value, null)
            : (null, result.Problem ?? Problem("FLOW_READ_FAILED", UiText.T("Reading {0} returned nothing.", path), 0));
    }

    private static async Task<ChainResult> StopAsync(StepLog log, string key, ApiProblem? problem)
    {
        var resolved = problem
                       ?? Problem("FLOW_STEP_FAILED",
                           UiText.T("The step did not complete and the service returned no reason."), 0);

        await log.FailedAsync(key, resolved.Detail);
        return log.Stopped(resolved);
    }

    private static ApiProblem Problem(string code, string detail, int status)
    {
        return new ApiProblem(code, detail, status, new Dictionary<string, string>());
    }

    private static string Money(decimal amount)
    {
        return amount.ToString("0.0000", CultureInfo.InvariantCulture);
    }

    private static string Quantity(decimal amount)
    {
        return amount.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private sealed class StepLog(Func<ChainStepResult, Task>? notify)
    {
        private readonly List<ChainStepResult> _results = [];

        public Task RunningAsync(string key)
        {
            return SetAsync(new ChainStepResult(key, ChainStepState.Running, null));
        }

        public Task DoneAsync(string key, string? detail = null)
        {
            return SetAsync(new ChainStepResult(key, ChainStepState.Done, detail));
        }

        public Task SkippedAsync(string key, string? detail = null)
        {
            return SetAsync(new ChainStepResult(key, ChainStepState.Skipped, detail));
        }

        public Task FailedAsync(string key, string? detail = null)
        {
            return SetAsync(new ChainStepResult(key, ChainStepState.Failed, detail));
        }

        public ChainResult Stopped(ApiProblem problem)
        {
            return new ChainResult(false, problem.Detail, problem, _results.ToArray());
        }

        public ChainResult Finished(string summary)
        {
            return new ChainResult(true, summary, null, _results.ToArray());
        }

        private async Task SetAsync(ChainStepResult result)
        {
            var index = _results.FindIndex(candidate =>
                string.Equals(candidate.Key, result.Key, StringComparison.Ordinal));

            if (index >= 0)
                _results[index] = result;
            else
                _results.Add(result);

            if (notify is not null) await notify(result);
        }
    }
}
