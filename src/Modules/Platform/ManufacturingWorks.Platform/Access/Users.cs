using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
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
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            if (request is null || (request.Email is null && request.Unlock is not true))
            {
                throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A user update requires an email address or an unlock flag.");
            }

            var session = principal.Session();
            session.Demand(PlatformPermissions.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.UserManage, tenantId, cancellationToken);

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
                LastFailedAttemptAt = request.Unlock == true ? null : user.LastFailedAttemptAt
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
                    SessionClaims.TenantScope,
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
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.UserManage, tenantId, cancellationToken);

            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == userId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_USER_NOT_FOUND, "No user matches the identifier.");

            if (user.IsActive)
            {
                var membership = await database.Memberships
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.UserId == userId, cancellationToken);

                if (membership is not null)
                {
                    await AccessSupport.EnsureNotLastAdminAsync(database, tenantId, membership.Id, cancellationToken);
                }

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
                        actorId = session.UserId
                    },
                    now,
                    http.TraceIdentifier));
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    SessionClaims.TenantScope,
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

    internal static class Unlock
    {
        internal static async Task<IResult> Handle(
            Guid userId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.UserManage, tenantId, cancellationToken);
            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == userId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_USER_NOT_FOUND, "No user matches the identifier.");

            var updated = user with
            {
                FailedAttempts = 0,
                LockedUntil = null,
                LastFailedAttemptAt = null
            };

            if (updated != user)
            {
                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

                database.Entry(user).CurrentValues.SetValues(updated);
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    SessionClaims.TenantScope,
                    tenantId,
                    "user.unlocked",
                    "AppUser",
                    user.Id,
                    new { user.FailedAttempts, user.LockedUntil, user.LastFailedAttemptAt },
                    new { updated.FailedAttempts, updated.LockedUntil, updated.LastFailedAttemptAt },
                    cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return Results.Ok(ViewOf(updated));
        }
    }

    internal sealed record TotpEnrollmentView(string Secret, string OtpauthUri);

    internal sealed record TotpStatusView(bool Enrolled, bool Confirmed);

    internal static class CurrentTotpStatus
    {
        internal static async Task<IResult> Handle(
            PlatformDbContext database,
            ClaimsPrincipal principal,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            var user = await database.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == session.UserId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");

            return Results.Ok(new TotpStatusView(user.TotpSecret is not null, user.TotpConfirmed));
        }
    }

    internal static class Reactivate
    {
        internal static async Task<IResult> Handle(
            Guid userId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.UserManage, tenantId, cancellationToken);

            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == userId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_USER_NOT_FOUND, "No user matches the identifier.");

            if (!user.IsActive)
            {
                var now = DateTimeOffset.UtcNow;
                var reactivated = user with { IsActive = true };

                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

                database.Entry(user).CurrentValues.SetValues(reactivated);
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    SessionClaims.TenantScope,
                    tenantId,
                    "user.reactivated",
                    "AppUser",
                    user.Id,
                    new { user.Email, user.IsActive },
                    new { reactivated.Email, reactivated.IsActive },
                    cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                user = reactivated;
            }

            return Results.Ok(ViewOf(user));
        }
    }

    internal sealed record TotpConfirmationView(bool Confirmed);

    internal sealed record TotpConfirmRequest(string? Code);

    internal static class EnrollTotp
    {
        internal static async Task<IResult> Handle(
            PlatformDbContext database,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == session.UserId, cancellationToken);

            if (user is null || !user.IsActive)
            {
                throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
            }

            if (user.TotpConfirmed)
            {
                throw new Rejection(RejectionCodes.PLATFORM_MFA_ALREADY_ENROLLED, "An authenticator is already confirmed for this account.");
            }

            var secret = Totp.GenerateSecret();
            var updated = user with
            {
                TotpSecret = secret,
                TotpConfirmed = false,
                LastTotpStep = null
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Entry(user).CurrentValues.SetValues(updated);

            if (session.TenantId is { } tenantId)
            {
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    SessionClaims.TenantScope,
                    tenantId,
                    "user.totp_enrolled",
                    "AppUser",
                    user.Id,
                    new { totpConfirmed = user.TotpConfirmed, hasTotpSecret = user.TotpSecret is not null },
                    new { totpConfirmed = false, hasTotpSecret = true },
                    cancellationToken);
            }

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(new TotpEnrollmentView(secret, Totp.OtpauthUri(user.Email, secret)));
        }
    }

    internal static class ConfirmTotp
    {
        internal static async Task<IResult> Handle(
            TotpConfirmRequest? request,
            PlatformDbContext database,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == session.UserId, cancellationToken);

            if (user is null || !user.IsActive)
            {
                throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
            }

            if (string.IsNullOrWhiteSpace(user.TotpSecret))
            {
                throw new Rejection(RejectionCodes.PLATFORM_MFA_NOT_ENROLLED, "Start authenticator enrollment before confirming a code.");
            }

            if (user.TotpConfirmed)
            {
                throw new Rejection(RejectionCodes.PLATFORM_MFA_ALREADY_ENROLLED, "An authenticator is already confirmed for this account.");
            }

            var now = DateTimeOffset.UtcNow;

            if (!Totp.TryVerify(user.TotpSecret, request?.Code, now, user.LastTotpStep, out var step))
            {
                throw new Rejection(RejectionCodes.PLATFORM_MFA_INVALID, "The authenticator code is invalid.");
            }

            var updated = user with
            {
                TotpConfirmed = true,
                LastTotpStep = step
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Entry(user).CurrentValues.SetValues(updated);

            if (session.TenantId is { } tenantId)
            {
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    SessionClaims.TenantScope,
                    tenantId,
                    "user.totp_confirmed",
                    "AppUser",
                    user.Id,
                    new { totpConfirmed = user.TotpConfirmed, lastTotpStep = user.LastTotpStep },
                    new { totpConfirmed = true, lastTotpStep = step },
                    cancellationToken);
            }

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(new TotpConfirmationView(true));
        }
    }

    internal static class ResetTotp
    {
        internal static async Task<IResult> Handle(
            Guid userId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.UserManage, tenantId, cancellationToken);

            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var user = await database.Users
                .FirstOrDefaultAsync(x => x.Id == userId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_USER_NOT_FOUND, "No user matches the identifier.");

            var now = DateTimeOffset.UtcNow;
            var updated = user with
            {
                TotpSecret = null,
                TotpConfirmed = false,
                LastTotpStep = null
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Entry(user).CurrentValues.SetValues(updated);
            await AccessSupport.RevokeUserSessions(database, user.Id, now, cancellationToken);
            await TenancySupport.AuditAsync(
                database,
                http,
                tenantId,
                null,
                session.UserId,
                SessionClaims.TenantScope,
                tenantId,
                "user.totp_reset",
                "AppUser",
                user.Id,
                new { totpConfirmed = user.TotpConfirmed, hasTotpSecret = user.TotpSecret is not null },
                new { totpConfirmed = false, hasTotpSecret = false },
                cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.NoContent();
        }
    }

    private static UserView ViewOf(AppUser user) =>
        new(user.Id, user.Email, user.IsActive, user.FailedAttempts, user.LockedUntil, user.CreatedAt);
}
