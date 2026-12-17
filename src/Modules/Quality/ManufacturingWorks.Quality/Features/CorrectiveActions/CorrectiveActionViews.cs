using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class CorrectiveActionViews
{
    internal static Task<CorrectiveAction?> FindAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid correctiveActionId,
        CancellationToken cancellationToken) =>
        database.CorrectiveActions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == correctiveActionId, cancellationToken);

    internal static async Task<CorrectiveAction?> LockAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid correctiveActionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.corrective_actions
            WHERE tenant_id = {tenantId} AND id = {correctiveActionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.CorrectiveActions
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == correctiveActionId, cancellationToken);
    }

    internal static async Task<Dictionary<Guid, List<Guid>>> LinksAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> correctiveActionIds,
        CancellationToken cancellationToken)
    {
        if (correctiveActionIds.Count == 0)
        {
            return [];
        }

        var links = await database.CorrectiveActionNonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && correctiveActionIds.Contains(x.CorrectiveActionId))
            .OrderBy(x => x.NonconformanceId)
            .ToListAsync(cancellationToken);

        return links
            .GroupBy(x => x.CorrectiveActionId)
            .ToDictionary(
                x => x.Key,
                x => x.Select(link => link.NonconformanceId).ToList());
    }

    internal static CorrectiveActionView View(
        CorrectiveAction action,
        IReadOnlyList<Guid> nonconformanceIds) => new(
        action.Id,
        action.ActionNumber,
        action.LegalEntityId,
        action.OwnerId,
        action.DueDate,
        action.Status,
        action.RootCause,
        action.ActionTaken,
        action.VerificationNote,
        nonconformanceIds,
        action.ClosedAt,
        action.Version);
}
