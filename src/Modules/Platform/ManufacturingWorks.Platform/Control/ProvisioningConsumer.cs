using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Control;

public sealed class ProvisioningConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ProvisioningConsumer> logger) : BackgroundService
{
    internal const string TenantProvisioningRequested = "TenantProvisioningRequested";
    internal const string LegalEntityProvisioningRequested = "LegalEntityProvisioningRequested";
    internal const string Consumer = "accounting-provisioning";

    private const int BatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Platform:ProvisioningPollSeconds") ?? 10);

        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Accounting provisioning sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                return;
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var provisioning = scope.ServiceProvider.GetRequiredService<ITenantAccountingProvisioning>();

        var pending = await database.OutboxMessages
            .AsNoTracking()
            .Where(x => (x.Type == TenantProvisioningRequested || x.Type == LegalEntityProvisioningRequested)
                && !database.ProcessedEvents.Any(processed =>
                    processed.TenantId == x.TenantId
                    && processed.Consumer == Consumer
                    && processed.EventId == x.Id))
            .OrderBy(x => x.OccurredAt)
            .ThenBy(x => x.Id)
            .Take(BatchSize)
            .Select(x => new { x.Id, x.TenantId, x.Type, x.Payload, x.OccurredAt })
            .ToListAsync(cancellationToken);

        foreach (var message in pending)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            TenantAccountingProvisionRequest request;

            try
            {
                request = Parse(message.Payload);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Provisioning request {EventId} could not be read.", message.Id);
                continue;
            }

            try
            {
                await ProcessAsync(
                    database,
                    provisioning,
                    message.TenantId,
                    message.Id,
                    message.Payload,
                    request,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Rejection rejection)
            {
                database.ChangeTracker.Clear();
                logger.LogWarning(
                    "Provisioning event {EventId} was rejected with {Code}.",
                    message.Id,
                    rejection.Code);
            }
            catch (Exception exception)
            {
                database.ChangeTracker.Clear();
                logger.LogWarning(
                    exception,
                    "Accounting provisioning for tenant {TenantId} legal entity {LegalEntityId} failed; queued for retry.",
                    request.TenantId,
                    request.LegalEntityId);
            }
        }
    }

    private static async Task ProcessAsync(
        PlatformDbContext database,
        ITenantAccountingProvisioning provisioning,
        Guid tenantId,
        Guid eventId,
        string payload,
        TenantAccountingProvisionRequest request,
        CancellationToken cancellationToken)
    {
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"provisioning-entity:{tenantId:N}:{request.LegalEntityId:N}"}, 0))",
            cancellationToken);

        var processed = await database.ProcessedEvents
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Consumer == Consumer
                    && x.EventId == eventId,
                cancellationToken);

        if (processed is not null)
        {
            if (!string.Equals(processed.PayloadHash, payloadHash, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_PROVISIONING_KEY_REUSED,
                    "The provisioning event payload conflicts with the previously processed payload.");
            }

            return;
        }

        var applied = await database.AccountingProvisioningMarks
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == request.TenantId && x.LegalEntityId == request.LegalEntityId,
                cancellationToken);

        if (!applied)
        {
            await provisioning.Provision(request, cancellationToken);

            database.AccountingProvisioningMarks.Add(new AccountingProvisioningMark
            {
                TenantId = request.TenantId,
                LegalEntityId = request.LegalEntityId,
                CompletedAt = now,
            });
        }

        database.ProcessedEvents.Add(new ProcessedEvent
        {
            TenantId = tenantId,
            Consumer = Consumer,
            EventId = eventId,
            PayloadHash = payloadHash,
            ProcessedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static TenantAccountingProvisionRequest Parse(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;

        return new TenantAccountingProvisionRequest(
            root.GetProperty("tenantId").GetGuid(),
            root.GetProperty("legalEntityId").GetGuid(),
            root.GetProperty("baseCurrency").GetString() ?? "",
            root.GetProperty("timeZone").GetString() ?? "",
            DateOnly.ParseExact(root.GetProperty("provisionDate").GetString() ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture),
            root.GetProperty("actorUserId").GetGuid());
    }
}
