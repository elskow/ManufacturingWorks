using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Contracts.Accounting;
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
            .Where(x => x.Type == TenantProvisioningRequested || x.Type == LegalEntityProvisioningRequested)
            .OrderBy(x => x.OccurredAt)
            .Take(BatchSize)
            .Select(x => new { x.Id, x.TenantId, x.Type, x.Payload, x.OccurredAt })
            .ToListAsync(cancellationToken);

        if (pending.Count == 0)
        {
            return;
        }

        var tenantIds = pending.Select(x => x.TenantId).Distinct().ToArray();
        var marks = await database.AccountingProvisioningMarks
            .AsNoTracking()
            .Where(x => tenantIds.Contains(x.TenantId))
            .Select(x => new { x.TenantId, x.LegalEntityId })
            .ToListAsync(cancellationToken);
        var completed = marks.Select(x => (x.TenantId, x.LegalEntityId)).ToHashSet();

        foreach (var message in pending)
        {
            TenantAccountingProvisionRequest request;

            try
            {
                request = Parse(message.Payload);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Provisioning request {EventId} could not be read.", message.Id);
                continue;
            }

            if (!completed.Add((request.TenantId, request.LegalEntityId)))
            {
                continue;
            }

            try
            {
                await provisioning.Provision(request, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                completed.Remove((request.TenantId, request.LegalEntityId));
                logger.LogWarning(
                    exception,
                    "Accounting provisioning for tenant {TenantId} legal entity {LegalEntityId} failed; queued for retry.",
                    request.TenantId,
                    request.LegalEntityId);
                continue;
            }

            database.AccountingProvisioningMarks.Add(new AccountingProvisioningMark
            {
                TenantId = request.TenantId,
                LegalEntityId = request.LegalEntityId,
                CompletedAt = DateTimeOffset.UtcNow,
            });
            await database.SaveChangesAsync(cancellationToken);
        }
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
