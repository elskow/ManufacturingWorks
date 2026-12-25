using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Inventory;

public sealed class AccountingRetryService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<AccountingRetryService> logger) : BackgroundService
{
    private const int BatchSize = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(configuration.GetValue<int?>("Inventory:AccountingRetryMinutes") ?? 2);

        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Stock posting accounting sweep failed.");
            }

            await timer.WaitForNextTickAsync(stoppingToken);
        }
    }

    private async Task SweepAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var accounting = scope.ServiceProvider.GetRequiredService<IAccountingPosting>();
        var legalEntities = scope.ServiceProvider.GetRequiredService<ILegalEntityDirectory>();

        await AdvisoryLocks.TryRunExclusiveAsync(
            database.Database,
            "worker:inventory:accounting_retry",
            token => SweepPendingAsync(database, accounting, legalEntities, token),
            stoppingToken);
    }

    private async Task SweepPendingAsync(
        InventoryDbContext database,
        IAccountingPosting accounting,
        ILegalEntityDirectory legalEntities,
        CancellationToken cancellationToken)
    {
        var pending = await database.StockPostings
            .AsNoTracking()
            .Where(x => x.AccountingEventType != ""
                        && (x.AccountingStatus == InventoryAccounting.Pending ||
                            x.AccountingStatus == InventoryAccounting.Failed))
            .OrderBy(x => x.PostedAt)
            .Take(BatchSize)
            .Select(x => new { x.TenantId, x.Id })
            .ToListAsync(cancellationToken);

        foreach (var candidate in pending)
            try
            {
                await RetryAsync(database, accounting, legalEntities, candidate.TenantId, candidate.Id, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Retrying accounting for stock posting {PostingId} failed.", candidate.Id);
            }
    }

    internal static async Task RetryAsync(
        InventoryDbContext database,
        IAccountingPosting accounting,
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid postingId,
        CancellationToken cancellationToken)
    {
        var posting = await database.StockPostings
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == postingId, cancellationToken);

        if (posting is null
            || posting.AccountingEventType.Length == 0
            || posting.AccountingStatus is not (InventoryAccounting.Pending or InventoryAccounting.Failed))
            return;

        var entity = await legalEntities.GetForTenant(tenantId, posting.LegalEntityId, cancellationToken);
        var outbox = await InventoryAccounting.FindOutboxAsync(database, tenantId, posting.Id, cancellationToken);
        var isAdjustment = posting.Kind == InventoryAccounting.AdjustmentKind;
        var isScrap = string.Equals(posting.AccountingEventType, InventoryAccounting.Scrap, StringComparison.Ordinal);
        var documentType = isAdjustment
            ? InventoryAccounting.StockAdjustmentDocumentType
            : isScrap
                ? "stock_disposition"
                : InventoryAccounting.StockPostingDocumentType;
        var documentId = isAdjustment || isScrap ? posting.SourceId : posting.Id;
        var idempotencyKey = isAdjustment
            ? AdjustmentAccounting.Key(posting.SourceId)
            : isScrap
                ? InventoryAccounting.ScrapKey(posting.SourceId)
                : InventoryAccounting.StockPostingKey(posting.Id);
        var amountCode = isAdjustment
            ? InventoryAccounting.AdjustmentAmountCode
            : isScrap
                ? "scrapValue"
                : InventoryAccounting.PostingAmountCode;

        await InventoryAccounting.PostAsync(
            accounting,
            database,
            entity,
            posting,
            posting.AccountingEventType,
            documentType,
            documentId,
            idempotencyKey,
            amountCode,
            posting.TotalValue,
            outbox,
            cancellationToken,
            posting.VarianceValue,
            posting.VarianceAccountingEventType);
    }
}