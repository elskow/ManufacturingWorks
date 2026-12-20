using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Access;

internal sealed record InvitationView(
    Guid Id,
    string Email,
    string RoleCode,
    string ScopeType,
    Guid ScopeId,
    string Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt,
    Guid InvitedByUserId);

internal sealed record InvitationCreatedView(
    Guid Id,
    string Email,
    string RoleCode,
    DateTimeOffset ExpiresAt,
    string Token);

internal static class Invitations
{
    internal static class Create
    {
        internal sealed record Request(string? Email, string? RoleCode, Guid? TenantId, string? ScopeType, Guid? ScopeId);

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
                throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "An invitation requires an email address and a role.");
            }

            var session = principal.Session();
            var tenantId = await AccessSupport.ResolveInvitationTenant(
                database,
                session,
                request.TenantId,
                cancellationToken);

            var email = AccessSupport.Email(request.Email);
            var roleCode = AccessSupport.Role(request.RoleCode);
            AccessSupport.RequireInvitationScope(request.ScopeType, request.ScopeId, tenantId);

            if (!session.IsPlatformOperator)
            {
                var decision = await evaluator.Evaluate(
                    new PermissionRequest(AccessSupport.UserManage, ScopeType.Tenant, tenantId),
                    cancellationToken);

                if (!decision.Permitted)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                        "Inviting a tenant member requires user management at the tenant scope.");
                }
            }

            var isMember = await (
                    from membership in database.Memberships.AsNoTracking()
                    join user in database.Users.AsNoTracking() on membership.UserId equals user.Id
                    where membership.TenantId == tenantId && user.Email == email
                    select membership.Id)
                .AnyAsync(cancellationToken);

            if (isMember)
            {
                throw new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_EXISTS, "The email address already holds a membership in this tenant.");
            }

            var now = DateTimeOffset.UtcNow;
            var pending = await database.Invitations
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.Email == email
                        && x.ConsumedAt == null
                        && x.ExpiresAt > now,
                    cancellationToken);

            if (pending)
            {
                throw new Rejection(RejectionCodes.PLATFORM_INVITATION_PENDING, "A pending invitation exists for the email address.");
            }

            var token = AccessSupport.CreateInvitationToken();
            var invitation = new Invitation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Email = email,
                RoleCode = roleCode,
                TokenHash = AccessSupport.HashToken(token),
                InvitedByUserId = session.UserId,
                CreatedAt = now,
                ExpiresAt = now + AccessSupport.InvitationLifetime,
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Invitations.Add(invitation);
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ActorUserId = session.UserId,
                ScopeType = session.IsPlatformOperator ? AccessSupport.PlatformScope : AccessSupport.TenantScope,
                ScopeId = session.IsPlatformOperator ? null : tenantId,
                Action = "invitation.created",
                EntityType = "Invitation",
                EntityId = invitation.Id,
                AfterJson = JsonSerializer.Serialize(new { invitation.Email, invitation.RoleCode, invitation.ExpiresAt }),
                CorrelationId = http.TraceIdentifier,
                OccurredAt = now,
            });
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Created(
                $"/api/v1/user-invitations/{invitation.Id}",
                new InvitationCreatedView(
                    invitation.Id,
                    invitation.Email,
                    invitation.RoleCode,
                    invitation.ExpiresAt,
                    token));
        }
    }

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
            var tenantId = await AccessSupport.ResolveInvitationTenant(
                database,
                session,
                AccessSupport.QueryGuid(request.Query["tenantId"], "tenantId"),
                cancellationToken);

            if (!session.IsPlatformOperator)
            {
                await AccessSupport.DemandTenantScopeAsync(authorizer, AccessSupport.UserManage, tenantId, cancellationToken);
            }

            var limit = request.Limit();
            var cursor = request.Cursor();
            var now = DateTimeOffset.UtcNow;

            var query = database.Invitations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ConsumedAt == null && x.ExpiresAt > now);

            if (cursor is { } after)
            {
                query = query.Where(x => x.Id > after);
            }

            var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

            var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);
            var views = items
                .Select(x => new InvitationView(
                    x.Id,
                    x.Email,
                    x.RoleCode,
                    AccessSupport.TenantScope,
                    x.TenantId,
                    "pending",
                    x.CreatedAt,
                    x.ExpiresAt,
                    null,
                    x.InvitedByUserId))
                .ToList();

            return Results.Ok(new PageView<InvitationView>(views, page));
        }
    }

    internal static class Revoke
    {
        internal static async Task<IResult> Handle(
            Guid invitationId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(AccessSupport.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, AccessSupport.UserManage, tenantId, cancellationToken);

            var invitation = await database.Invitations
                .FirstOrDefaultAsync(x => x.Id == invitationId && x.TenantId == tenantId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No invitation matches the identifier.");

            if (invitation.ConsumedAt is not null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_INVITATION_CONSUMED, "The invitation was already accepted.");
            }

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Invitations.Remove(invitation);
            await TenancySupport.AuditAsync(
                database,
                http,
                tenantId,
                null,
                session.UserId,
                AccessSupport.TenantScope,
                tenantId,
                "invitation.revoked",
                "Invitation",
                invitation.Id,
                new { invitation.Email, invitation.RoleCode, invitation.ExpiresAt },
                null,
                cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.NoContent();
        }
    }

    internal static class Accept
    {
        internal sealed record Request(string? Token, string? Password);

        internal static async Task<IResult> Handle(
            Guid invitationId,
            Request request,
            PlatformDbContext database,
            PasswordHashing hashing,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Token))
            {
                throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The invitation token is not valid.");
            }

            var now = DateTimeOffset.UtcNow;
            var invitation = await database.Invitations
                .FirstOrDefaultAsync(x => x.Id == invitationId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No invitation matches the identifier.");

            if (!AccessSupport.TokenMatches(request.Token, invitation.TokenHash))
            {
                throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The invitation token is not valid.");
            }

            if (invitation.ConsumedAt is not null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_INVITATION_CONSUMED, "The invitation was already accepted.");
            }

            if (invitation.ExpiresAt <= now)
            {
                throw new Rejection(RejectionCodes.PLATFORM_INVITATION_EXPIRED, "The invitation expired 7 days after issue.");
            }

            if (!RoleCatalog.Contains(invitation.RoleCode) || RoleCatalog.IsPlatformRole(invitation.RoleCode))
            {
                throw new Rejection(RejectionCodes.PLATFORM_ROLE_UNKNOWN, "The invited role cannot be granted to a tenant membership.");
            }

            var existingUser = await database.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Email == invitation.Email, cancellationToken);

            if (existingUser is not null)
            {
                var member = await database.Memberships
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.TenantId == invitation.TenantId && x.UserId == existingUser.Id,
                        cancellationToken);

                throw member
                    ? new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_EXISTS, "The email address already holds a membership in this tenant.")
                    : new Rejection(RejectionCodes.PLATFORM_USER_EXISTS, "An account with the email address already exists.");
            }

            var password = AccessSupport.Password(request.Password);

            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = invitation.Email,
                PasswordHash = hashing.Hash(password),
                IsActive = true,
                CreatedAt = now,
            };

            var membership = new Membership
            {
                Id = Guid.NewGuid(),
                TenantId = invitation.TenantId,
                UserId = user.Id,
                Status = PlatformStatuses.Active,
                CreatedAt = now,
            };

            var assignment = new RoleAssignment
            {
                Id = Guid.NewGuid(),
                MembershipId = membership.Id,
                UserId = user.Id,
                RoleCode = invitation.RoleCode,
                ScopeType = AccessSupport.TenantScope,
                ScopeId = null,
                EffectiveFrom = now,
                CreatedAt = now,
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Users.Add(user);
            database.Memberships.Add(membership);
            database.RoleAssignments.Add(assignment);
            database.Entry(invitation).CurrentValues.SetValues(invitation with { ConsumedAt = now });
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = invitation.TenantId,
                ActorUserId = user.Id,
                ScopeType = AccessSupport.TenantScope,
                ScopeId = invitation.TenantId,
                Action = "invitation.accepted",
                EntityType = "Invitation",
                EntityId = invitation.Id,
                AfterJson = JsonSerializer.Serialize(new { invitation.Email, invitation.RoleCode }),
                CorrelationId = http.TraceIdentifier,
                OccurredAt = now,
            });
            AccessSupport.AddRoleAssignmentChangedEvent(database, http, invitation.TenantId, user.Id, assignment.RoleCode, assignment.ScopeType, assignment.ScopeId, "created", now);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                throw new Rejection(RejectionCodes.PLATFORM_USER_EXISTS, "An account with the email address already exists.");
            }

            return Results.Ok(new MembershipView(
                membership.Id,
                membership.UserId,
                user.Email,
                membership.Status,
                [assignment.RoleCode],
                membership.CreatedAt));
        }
    }
}
