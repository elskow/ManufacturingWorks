using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Access;

internal sealed record UserView(
    Guid Id,
    string Email,
    bool IsActive,
    int FailedAttempts,
    DateTimeOffset? LockedUntil,
    DateTimeOffset CreatedAt);

internal sealed class UserDirectory(PlatformDbContext database) : IUserDirectory
{
    public async Task<IReadOnlyDictionary<Guid, string>> GetEmails(
        Guid tenantId,
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var users = await (
                from membership in database.Memberships.AsNoTracking()
                join user in database.Users.AsNoTracking() on membership.UserId equals user.Id
                where membership.TenantId == tenantId && userIds.Contains(user.Id)
                select new { user.Id, user.Email })
            .ToListAsync(cancellationToken);

        return users
            .GroupBy(user => user.Id)
            .ToDictionary(group => group.Key, group => group.First().Email);
    }
}

internal static class Users
{
    internal static class Update
    {
        internal sealed record Request(string? Email, bool? Unlock);

        internal static async Task<IResult> Handle(
            Guid userId,
            Request request,
            PlatformDbContext database,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            if (request is null || (request.Email is null && request.Unlock is not true))
            {
                throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A user update requires an email address or an unlock flag.");
            }

            var session = principal.Session();
            session.Demand(AccessSupport.UserManage);
            var tenantId = session.RequiredTenantId;

            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == userId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_USER_NOT_FOUND, "No user matches the identifier.");

            string? email = null;

            if (request.Email is not null)
            {
                email = AccessSupport.Email(request.Email);

                if (email != user.Email)
                {
                    var taken = await database.Users
                        .AsNoTracking()
                        .AnyAsync(x => x.Id != user.Id && x.Email == email, cancellationToken);

                    if (taken)
                    {
                        throw new Rejection(RejectionCodes.PLATFORM_USER_EXISTS, "An account with the email address already exists.");
                    }
                }
            }

            var updated = user with
            {
                Email = email ?? user.Email,
                FailedAttempts = request.Unlock == true ? 0 : user.FailedAttempts,
                LockedUntil = request.Unlock == true ? null : user.LockedUntil,
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Entry(user).CurrentValues.SetValues(updated);

            try
            {
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    AccessSupport.TenantScope,
                    tenantId,
                    "user.updated",
                    "AppUser",
                    user.Id,
                    new { user.Email, user.IsActive, user.LockedUntil },
                    new { updated.Email, updated.IsActive, updated.LockedUntil },
                    cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                throw new Rejection(RejectionCodes.PLATFORM_USER_EXISTS, "An account with the email address already exists.");
            }

            return Results.Ok(ViewOf(updated));
        }
    }

    internal static class Deactivate
    {
        internal static async Task<IResult> Handle(
            Guid userId,
            PlatformDbContext database,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(AccessSupport.UserManage);
            var tenantId = session.RequiredTenantId;

            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == userId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_USER_NOT_FOUND, "No user matches the identifier.");

            if (user.IsActive)
            {
                var now = DateTimeOffset.UtcNow;
                var deactivated = user with { IsActive = false };

                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

                database.Entry(user).CurrentValues.SetValues(deactivated);
                var revokedSessionIds = await AccessSupport.RevokeUserSessions(database, user.Id, now, cancellationToken);
                var eventId = Guid.NewGuid();
                PlatformOutbox.Add(database, PlatformOutbox.Create(
                    tenantId,
                    eventId,
                    "UserDeactivated",
                    new
                    {
                        eventId,
                        tenantId,
                        userId = user.Id,
                        deactivatedAt = now,
                        revokedSessionIds,
                        actorId = session.UserId,
                    },
                    now,
                    http.TraceIdentifier));
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    AccessSupport.TenantScope,
                    tenantId,
                    "user.deactivated",
                    "AppUser",
                    user.Id,
                    new { user.Email, user.IsActive },
                    new { deactivated.Email, deactivated.IsActive },
                    cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                user = deactivated;
            }

            return Results.Ok(ViewOf(user));
        }
    }

    private static UserView ViewOf(AppUser user) =>
        new(user.Id, user.Email, user.IsActive, user.FailedAttempts, user.LockedUntil, user.CreatedAt);
}
