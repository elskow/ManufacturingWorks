using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Access;

internal sealed record MembershipView(
    Guid Id,
    Guid UserId,
    string Email,
    string Status,
    IReadOnlyList<string> Roles,
    bool UserActive,
    DateTimeOffset CreatedAt,
    int FailedAttempts,
    DateTimeOffset? LockedUntil);

internal static class Memberships
{
    internal static class List
    {
        internal static async Task<IResult> Handle(
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpRequest request,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.UserManage, tenantId, cancellationToken);

            var limit = request.Limit();
            var cursor = request.Cursor();

            var query = database.Memberships
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId);

            if (cursor is { } after)
            {
                query = query.Where(x => x.Id > after);
            }

            var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

            var membershipIds = items.Select(x => x.Id).ToList();
            var userIds = items.Select(x => x.UserId).Distinct().ToList();

            var userRows = await database.Users
                .AsNoTracking()
                .Where(x => userIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Email, x.IsActive, x.FailedAttempts, x.LockedUntil })
                .ToListAsync(cancellationToken);
            var emails = userRows.ToDictionary(x => x.Id, x => x.Email);
            var userActive = userRows.ToDictionary(x => x.Id, x => x.IsActive);
            var failedAttempts = userRows.ToDictionary(x => x.Id, x => x.FailedAttempts);
            var lockedUntil = userRows.ToDictionary(x => x.Id, x => x.LockedUntil);

            var roles = await database.RoleAssignments
                .AsNoTracking()
                .Where(x => x.MembershipId != null && membershipIds.Contains(x.MembershipId.Value))
                .Select(x => new { x.MembershipId, x.RoleCode })
                .ToListAsync(cancellationToken);

            var rolesByMembership = roles
                .GroupBy(x => x.MembershipId!.Value)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<string>)group
                        .Select(x => x.RoleCode)
                        .Distinct()
                        .OrderBy(x => x, StringComparer.Ordinal)
                        .ToList());

            var views = items
                .Select(x => new MembershipView(
                    x.Id,
                    x.UserId,
                    emails.GetValueOrDefault(x.UserId, ""),
                    x.Status,
                    rolesByMembership.GetValueOrDefault(x.Id, []),
                    userActive.GetValueOrDefault(x.UserId),
                    x.CreatedAt,
                    failedAttempts.GetValueOrDefault(x.UserId),
                    lockedUntil.GetValueOrDefault(x.UserId)))
                .ToList();

            var page = Paging.Meta(items, hasMore, x => x.Id);

            return Results.Ok(new PageView<MembershipView>(views, page));
        }
    }

    internal static class Create
    {
        internal sealed record Request(string? Email, string? RoleCode);

        internal static async Task<IResult> Handle(
            Request request,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            if (request is null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A membership requires an email address and a role.");
            }

            var session = principal.Session();
            session.Demand(PlatformPermissions.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.UserManage, tenantId, cancellationToken);
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.RoleAssign, tenantId, cancellationToken);

            var email = AccessSupport.Email(request.Email);
            var roleCode = AccessSupport.Role(request.RoleCode);

            var user = await database.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Email == email && x.IsActive, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_USER_NOT_FOUND, "No active user matches the email address.");

            var exists = await database.Memberships
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.UserId == user.Id, cancellationToken);

            if (exists)
            {
                throw new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_EXISTS, "The user already holds a membership in this tenant.");
            }

            var now = DateTimeOffset.UtcNow;
            var membership = new Membership
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                UserId = user.Id,
                Status = PlatformStatuses.Active,
                CreatedAt = now
            };

            var assignment = new RoleAssignment
            {
                Id = Guid.NewGuid(),
                MembershipId = membership.Id,
                UserId = user.Id,
                RoleCode = roleCode,
                ScopeType = SessionClaims.TenantScope,
                ScopeId = null,
                EffectiveFrom = now,
                CreatedAt = now
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Memberships.Add(membership);
            database.RoleAssignments.Add(assignment);
            AccessSupport.AddRoleAssignmentChangedEvent(database, http, tenantId, user.Id, assignment.RoleCode, assignment.ScopeType, assignment.ScopeId, "created", assignment.EffectiveFrom);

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
                    "membership.created",
                    "Membership",
                    membership.Id,
                    null,
                    new { membership.UserId, membership.Status, roleCode },
                    cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                throw new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_EXISTS, "The user already holds a membership in this tenant.");
            }

            return Results.Created(
                $"/api/v1/memberships/{membership.Id}",
                new MembershipView(
                    membership.Id,
                    membership.UserId,
                    user.Email,
                    membership.Status,
                    [roleCode],
                    user.IsActive,
                    membership.CreatedAt,
                    user.FailedAttempts,
                    user.LockedUntil));
        }
    }

    internal static class Suspend
    {
        internal sealed record Request(string? ReasonCode);

        internal static async Task<IResult> Handle(
            Guid membershipId,
            Request? request,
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

            var membership = await database.Memberships
                .FirstOrDefaultAsync(x => x.Id == membershipId && x.TenantId == tenantId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No membership matches the identifier.");

            if (membership.UserId == session.UserId)
            {
                throw new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_PROTECTED, "A user cannot suspend their own membership.");
            }

            var platformRole = await database.RoleAssignments
                .AsNoTracking()
                .AnyAsync(
                    x => x.UserId == membership.UserId
                        && x.MembershipId == null
                        && x.ScopeType == SessionClaims.PlatformScope,
                    cancellationToken);

            if (platformRole)
            {
                throw new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_PROTECTED, "A platform operator membership cannot be suspended.");
            }

            if (membership.Status != "suspended")
            {
                await AccessSupport.EnsureNotLastAdminAsync(database, tenantId, membership.Id, cancellationToken);
                var previousStatus = membership.Status;
                var now = DateTimeOffset.UtcNow;
                var suspended = membership with { Status = "suspended" };

                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

                database.Entry(membership).CurrentValues.SetValues(suspended);
                await AccessSupport.RevokeMembershipSessions(database, membership.Id, now, cancellationToken);
                var eventId = Guid.NewGuid();
                PlatformOutbox.Add(database, PlatformOutbox.Create(
                    tenantId,
                    eventId,
                    "MembershipSuspended",
                    new
                    {
                        eventId,
                        tenantId,
                        userId = suspended.UserId,
                        membershipId = suspended.Id,
                        suspendedAt = now,
                        reasonCode = request?.ReasonCode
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
                    "membership.suspended",
                    "Membership",
                    membership.Id,
                    new { Status = previousStatus, request?.ReasonCode },
                    new { suspended.Status, request?.ReasonCode },
                    cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                membership = suspended;
            }

            return Results.Ok(await ViewOf(database, membership, cancellationToken));
        }
    }

    internal static class Reactivate
    {
        internal static async Task<IResult> Handle(
            Guid membershipId,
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

            var membership = await database.Memberships
                .FirstOrDefaultAsync(x => x.Id == membershipId && x.TenantId == tenantId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No membership matches the identifier.");

            if (membership.Status != PlatformStatuses.Active)
            {
                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

                var previousStatus = membership.Status;
                var active = membership with { Status = PlatformStatuses.Active };
                database.Entry(membership).CurrentValues.SetValues(active);
                await TenancySupport.AuditAsync(
                    database,
                    http,
                    tenantId,
                    null,
                    session.UserId,
                    SessionClaims.TenantScope,
                    tenantId,
                    "membership.reactivated",
                    "Membership",
                    membership.Id,
                    new { Status = previousStatus },
                    new { active.Status },
                    cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                membership = active;
            }

            return Results.Ok(await ViewOf(database, membership, cancellationToken));
        }
    }

    private static async Task<MembershipView> ViewOf(
        PlatformDbContext database,
        Membership membership,
        CancellationToken cancellationToken)
    {
        var userRow = await database.Users
            .AsNoTracking()
            .Where(x => x.Id == membership.UserId)
            .Select(x => new { x.Email, x.IsActive, x.FailedAttempts, x.LockedUntil })
            .SingleOrDefaultAsync(cancellationToken);

        var roles = await AccessSupport.RolesOf(database, membership.Id, cancellationToken);

        return new MembershipView(
            membership.Id,
            membership.UserId,
            userRow?.Email ?? "",
            membership.Status,
            roles,
            userRow?.IsActive ?? false,
            membership.CreatedAt,
            userRow?.FailedAttempts ?? 0,
            userRow?.LockedUntil);
    }
}
