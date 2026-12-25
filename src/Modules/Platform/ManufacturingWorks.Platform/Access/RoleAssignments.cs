using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Access;

internal sealed record RoleAssignmentView(
    Guid Id,
    Guid MembershipId,
    Guid UserId,
    string RoleCode,
    string ScopeType,
    Guid? ScopeId,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset CreatedAt);

internal static class RoleAssignments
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
            session.Demand(PlatformPermissions.RoleAssign);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, PlatformPermissions.RoleAssign, tenantId, cancellationToken);

            var limit = request.Limit();
            var cursor = request.Cursor();
            var membershipId = AccessSupport.QueryGuid(request.Query["membershipId"], "membershipId");
            var userId = AccessSupport.QueryGuid(request.Query["userId"], "userId");
            var scopeType = AccessSupport.ScopeFilter(request.Query["scopeType"]);
            var scopeId = AccessSupport.QueryGuid(request.Query["scopeId"], "scopeId");

            var query =
                from assignment in database.RoleAssignments.AsNoTracking()
                join membership in database.Memberships.AsNoTracking() on assignment.MembershipId equals membership.Id
                where membership.TenantId == tenantId
                select new { Assignment = assignment, membership.UserId };

            if (membershipId is { } membershipFilter)
            {
                query = query.Where(x => x.Assignment.MembershipId == membershipFilter);
            }

            if (userId is { } userFilter)
            {
                query = query.Where(x => x.UserId == userFilter);
            }

            if (scopeType is not null)
            {
                query = query.Where(x => x.Assignment.ScopeType == scopeType);
            }

            if (scopeId is { } scopeFilter)
            {
                query = query.Where(x => x.Assignment.ScopeId == scopeFilter);
            }

            if (cursor is { } after)
            {
                query = query.Where(x => x.Assignment.Id > after);
            }

            var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Assignment.Id),
            limit,
            cancellationToken);

            var views = items
                .Select(x => new RoleAssignmentView(
                    x.Assignment.Id,
                    x.Assignment.MembershipId!.Value,
                    x.UserId,
                    x.Assignment.RoleCode,
                    x.Assignment.ScopeType,
                    x.Assignment.ScopeId,
                    x.Assignment.EffectiveFrom,
                    x.Assignment.CreatedAt))
                .ToList();

            var page = Paging.Meta(items, hasMore, x => x.Assignment.Id);

            return Results.Ok(new PageView<RoleAssignmentView>(views, page));
        }
    }

    internal static class Create
    {
        internal sealed record Request(
            Guid? MembershipId,
            Guid? UserId,
            string? RoleCode,
            string? ScopeType,
            Guid? ScopeId,
            DateTimeOffset? EffectiveFrom);

        internal static async Task<IResult> Handle(
            Request request,
            PlatformDbContext database,
            IPermissionEvaluator evaluator,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            if (request is null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A role assignment requires a membership, a role, and a scope.");
            }

            var session = principal.Session();
            session.Demand(PlatformPermissions.RoleAssign);
            var tenantId = session.RequiredTenantId;

            Membership? membership;

            if (request.MembershipId is { } membershipId)
            {
                membership = await database.Memberships
                    .FirstOrDefaultAsync(x => x.Id == membershipId && x.TenantId == tenantId, cancellationToken);
            }
            else if (request.UserId is { } userId)
            {
                membership = await database.Memberships
                    .FirstOrDefaultAsync(x => x.UserId == userId && x.TenantId == tenantId, cancellationToken);
            }
            else
            {
                throw new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_REQUIRED, "A membership or user identifier is required.");
            }

            if (membership is null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The assignee holds no membership in this tenant.");
            }

            var roleCode = AccessSupport.Role(request.RoleCode);
            var (scopeType, scopeId) = await AccessSupport.ResolveAssignmentScope(
                database,
                evaluator,
                request.ScopeType,
                request.ScopeId,
                tenantId,
                cancellationToken);

            var duplicate = scopeId is { } scopedId
                ? await database.RoleAssignments
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.MembershipId == membership.Id
                            && x.RoleCode == roleCode
                            && x.ScopeType == scopeType
                            && x.ScopeId == scopedId,
                        cancellationToken)
                : await database.RoleAssignments
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.MembershipId == membership.Id
                            && x.RoleCode == roleCode
                            && x.ScopeType == scopeType
                            && x.ScopeId == null,
                        cancellationToken);

            if (duplicate)
            {
                throw new Rejection(RejectionCodes.PLATFORM_ROLE_ASSIGNMENT_EXISTS, "The membership already holds this role at this scope.");
            }

            var now = DateTimeOffset.UtcNow;
            var assignment = new RoleAssignment
            {
                Id = Guid.NewGuid(),
                MembershipId = membership.Id,
                UserId = membership.UserId,
                RoleCode = roleCode,
                ScopeType = scopeType,
                ScopeId = scopeId,
                EffectiveFrom = request.EffectiveFrom ?? now,
                CreatedAt = now
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.RoleAssignments.Add(assignment);
            AccessSupport.AddRoleAssignmentChangedEvent(database, http, tenantId, membership.UserId, assignment.RoleCode, assignment.ScopeType, assignment.ScopeId, "created", assignment.EffectiveFrom);
            await TenancySupport.AuditAsync(
                database,
                http,
                tenantId,
                null,
                session.UserId,
                SessionClaims.TenantScope,
                tenantId,
                "role-assignment.created",
                "RoleAssignment",
                assignment.Id,
                null,
                new { assignment.MembershipId, assignment.UserId, assignment.RoleCode, assignment.ScopeType, assignment.ScopeId },
                cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Created(
                $"/api/v1/role-assignments/{assignment.Id}",
                new RoleAssignmentView(
                    assignment.Id,
                    membership.Id,
                    membership.UserId,
                    assignment.RoleCode,
                    assignment.ScopeType,
                    assignment.ScopeId,
                    assignment.EffectiveFrom,
                    assignment.CreatedAt));
        }
    }

    internal static class Delete
    {
        internal static async Task<IResult> Handle(
            Guid roleAssignmentId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(PlatformPermissions.RoleAssign);
            var tenantId = session.RequiredTenantId;

            var assignment = await database.RoleAssignments
                .FirstOrDefaultAsync(
                    x => x.Id == roleAssignmentId
                        && x.MembershipId != null
                        && database.Memberships.Any(membership => membership.Id == x.MembershipId && membership.TenantId == tenantId),
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No role assignment matches the identifier.");

            var (deleteScopeType, deleteScopeId) = assignment.ScopeType switch
            {
                SessionClaims.TenantScope => (ScopeType.Tenant, tenantId),
                "organization" => (ScopeType.Organization, assignment.ScopeId ?? Guid.Empty),
                "legal_entity" => (ScopeType.LegalEntity, assignment.ScopeId ?? Guid.Empty),
                "facility" => (ScopeType.Facility, assignment.ScopeId ?? Guid.Empty),
                "warehouse" => (ScopeType.Warehouse, assignment.ScopeId ?? Guid.Empty),
                _ => throw new Rejection(RejectionCodes.PLATFORM_SCOPE_FORBIDDEN, "The assignment scope is not recognized.")
            };

            if (deleteScopeId == Guid.Empty && assignment.ScopeType != SessionClaims.TenantScope)
            {
                throw new Rejection(RejectionCodes.PLATFORM_SCOPE_FORBIDDEN, "The assignment scope is not recognized.");
            }

            await authorizer.DemandScope(PlatformPermissions.RoleAssign, deleteScopeType, deleteScopeId, cancellationToken);

            var now = DateTimeOffset.UtcNow;
            var activeMembershipIds = await (
                    from membership in database.Memberships.AsNoTracking()
                    join user in database.Users.AsNoTracking() on membership.UserId equals user.Id
                    where membership.TenantId == tenantId
                        && membership.Status == PlatformStatuses.Active
                        && user.IsActive
                    select membership.Id)
                .ToListAsync(cancellationToken);
            var removingActiveAssignment = assignment.MembershipId is { } targetMembershipId
                && activeMembershipIds.Contains(targetMembershipId)
                && assignment.EffectiveFrom <= now;

            if (removingActiveAssignment)
            {
                if (RoleCatalog.Grants(assignment.RoleCode, PlatformPermissions.RoleAssign))
                {
                    var grantingRoles = RoleCatalog.RoleCodes
                        .Where(roleCode => RoleCatalog.Grants(roleCode, PlatformPermissions.RoleAssign))
                        .ToArray();

                    var anotherAdministrator = await database.RoleAssignments
                        .AsNoTracking()
                        .AnyAsync(
                            x => x.Id != assignment.Id
                                && x.MembershipId != null
                                && activeMembershipIds.Contains(x.MembershipId.Value)
                                && grantingRoles.Contains(x.RoleCode)
                                && x.EffectiveFrom <= now,
                            cancellationToken);

                    if (!anotherAdministrator)
                    {
                        throw new Rejection(RejectionCodes.PLATFORM_LAST_ADMIN, "The tenant must keep at least one active role assignment that grants platform.role.assign.");
                    }
                }

                if (assignment.RoleCode == "tenant-admin")
                {
                    var anotherTenantAdministrator = await database.RoleAssignments
                        .AsNoTracking()
                        .AnyAsync(
                            x => x.Id != assignment.Id
                                && x.MembershipId != null
                                && activeMembershipIds.Contains(x.MembershipId.Value)
                                && x.RoleCode == "tenant-admin"
                                && x.EffectiveFrom <= now,
                            cancellationToken);

                    if (!anotherTenantAdministrator)
                    {
                        throw new Rejection(RejectionCodes.PLATFORM_LAST_ADMIN, "The tenant must keep at least one active tenant-admin membership.");
                    }
                }
            }

            var userId = assignment.UserId ?? await database.Memberships
                .AsNoTracking()
                .Where(x => x.Id == assignment.MembershipId)
                .Select(x => x.UserId)
                .FirstAsync(cancellationToken);

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.RoleAssignments.Remove(assignment);
            AccessSupport.AddRoleAssignmentChangedEvent(database, http, tenantId, userId, assignment.RoleCode, assignment.ScopeType, assignment.ScopeId, "deleted", now);
            await TenancySupport.AuditAsync(
                database,
                http,
                tenantId,
                null,
                session.UserId,
                SessionClaims.TenantScope,
                tenantId,
                "role-assignment.deleted",
                "RoleAssignment",
                assignment.Id,
                new { assignment.MembershipId, assignment.UserId, assignment.RoleCode, assignment.ScopeType, assignment.ScopeId },
                null,
                cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.NoContent();
        }
    }
}
