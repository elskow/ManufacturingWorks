using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Access;

internal sealed record InvitationView(
    Guid Id,
    string Email,
    string ScopeType,
    Guid ScopeId,
    string Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? RevokedAt,
    Guid InvitedByUserId,
    string? Token,
    bool EmailSent);

internal static class Invitations
{
    internal static string StatusOf(Invitation invitation, DateTimeOffset now) =>
        invitation.RevokedAt is not null
            ? "revoked"
            : invitation.ConsumedAt is not null
                ? "consumed"
                : invitation.ExpiresAt <= now ? "expired" : "pending";
    internal static class Create
    {
        internal sealed record Request(string? Email, string? ScopeType, Guid? ScopeId);

        internal static async Task<IResult> Handle(
            Request request,
            PlatformDbContext database,
            IPermissionEvaluator evaluator,
            SmtpInvitationMailer mailer,
            ILoggerFactory loggerFactory,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            if (request is null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "An invitation requires an email address.");
            }

            var session = principal.Session();
            var tenantId = session.IsPlatformOperator
                ? await AccessSupport.ResolveInvitationTenant(database, session, request.ScopeId, cancellationToken)
                : session.RequiredTenantId;

            var email = AccessSupport.Email(request.Email);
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
                .Where(x => x.TenantId == tenantId
                    && x.Email == email
                    && x.ConsumedAt == null
                    && x.RevokedAt == null
                    && x.ExpiresAt > now)
                .ToListAsync(cancellationToken);

            var token = TokenIssuer.CreateOpaqueToken();
            var invitation = new Invitation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Email = email,
                TokenHash = TokenIssuer.HashOpaqueToken(token),
                InvitedByUserId = session.UserId,
                CreatedAt = now,
                ExpiresAt = now + AccessSupport.InvitationLifetime
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            foreach (var existing in pending)
            {
                var revoked = existing with { RevokedAt = now };
                database.Entry(existing).CurrentValues.SetValues(revoked);
                database.AuditRecords.Add(new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    ActorUserId = session.UserId,
                    ScopeType = session.IsPlatformOperator ? SessionClaims.PlatformScope : SessionClaims.TenantScope,
                    ScopeId = session.IsPlatformOperator ? null : tenantId,
                    Action = "invitation.revoked",
                    EntityType = "Invitation",
                    EntityId = existing.Id,
                    BeforeJson = JsonSerializer.Serialize(new { existing.Email, existing.ExpiresAt, existing.RevokedAt }),
                    AfterJson = JsonSerializer.Serialize(new { existing.Email, existing.ExpiresAt, revoked.RevokedAt }),
                    CorrelationId = http.TraceIdentifier,
                    OccurredAt = now
                });
            }

            database.Invitations.Add(invitation);
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ActorUserId = session.UserId,
                ScopeType = session.IsPlatformOperator ? SessionClaims.PlatformScope : SessionClaims.TenantScope,
                ScopeId = session.IsPlatformOperator ? null : tenantId,
                Action = "invitation.created",
                EntityType = "Invitation",
                EntityId = invitation.Id,
                AfterJson = JsonSerializer.Serialize(new { invitation.Email, invitation.ExpiresAt }),
                CorrelationId = http.TraceIdentifier,
                OccurredAt = now
            });
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var emailSent = false;

            try
            {
                emailSent = await mailer.SendAsync(invitation.Email, invitation.Id, token, invitation.ExpiresAt, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                loggerFactory.CreateLogger("Invitations").LogWarning(exception, "Invitation email to {Email} failed.", invitation.Email);
            }

            return Results.Created(
                $"/api/v1/user-invitations/{invitation.Id}",
                new InvitationView(
                    invitation.Id,
                    invitation.Email,
                    SessionClaims.TenantScope,
                    tenantId,
                    "pending",
                    invitation.CreatedAt,
                    invitation.ExpiresAt,
                    null,
                    null,
                    session.UserId,
                    token,
                    emailSent));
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
            var statusFilter = request.Query["status"].ToString().Trim().ToLowerInvariant();

            if (statusFilter is not ("" or "all" or "pending" or "revoked" or "consumed" or "expired"))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status must be pending, revoked, consumed, or expired.",
                    new Dictionary<string, string> { ["status"] = "pending, revoked, consumed, or expired." });
            }

            var query = database.Invitations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId);

            query = statusFilter switch
            {
                "pending" => query.Where(x => x.ConsumedAt == null && x.RevokedAt == null && x.ExpiresAt > now),
                "revoked" => query.Where(x => x.RevokedAt != null),
                "consumed" => query.Where(x => x.ConsumedAt != null),
                "expired" => query.Where(x => x.ConsumedAt == null && x.RevokedAt == null && x.ExpiresAt <= now),
                _ => query
            };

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
                    SessionClaims.TenantScope,
                    x.TenantId,
                    StatusOf(x, now),
                    x.CreatedAt,
                    x.ExpiresAt,
                    x.ConsumedAt,
                    x.RevokedAt,
                    x.InvitedByUserId,
                    null,
                    false))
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

            if (invitation.RevokedAt is not null)
            {
                return Results.Ok(ViewOf(invitation, tenantId));
            }

            var now = DateTimeOffset.UtcNow;
            var updated = invitation with { RevokedAt = now };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Entry(invitation).CurrentValues.SetValues(updated);
            await TenancySupport.AuditAsync(
                database,
                http,
                tenantId,
                null,
                session.UserId,
                SessionClaims.TenantScope,
                tenantId,
                "invitation.revoked",
                "Invitation",
                invitation.Id,
                new { invitation.Email, invitation.ExpiresAt, invitation.ConsumedAt, invitation.RevokedAt },
                new { updated.Email, updated.ExpiresAt, updated.ConsumedAt, updated.RevokedAt },
                cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(ViewOf(updated, tenantId));
        }

        private static InvitationView ViewOf(Invitation invitation, Guid tenantId) =>
            new(
                invitation.Id,
                invitation.Email,
                SessionClaims.TenantScope,
                tenantId,
                StatusOf(invitation, DateTimeOffset.UtcNow),
                invitation.CreatedAt,
                invitation.ExpiresAt,
                invitation.ConsumedAt,
                invitation.RevokedAt,
                invitation.InvitedByUserId,
                null,
                false);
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

            if (!TokenIssuer.OpaqueTokenMatches(request.Token, invitation.TokenHash))
            {
                throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The invitation token is not valid.");
            }

            if (invitation.ConsumedAt is not null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_INVITATION_CONSUMED, "The invitation was already accepted.");
            }

            if (invitation.RevokedAt is not null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_INVITATION_REVOKED, "The invitation was revoked.");
            }

            if (invitation.ExpiresAt <= now)
            {
                throw new Rejection(RejectionCodes.PLATFORM_INVITATION_EXPIRED, "The invitation expired 7 days after issue.");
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

            var password = PasswordPolicy.Validate(request.Password, "password", RejectionCodes.PLATFORM_SETTING_VALUE_INVALID);

            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = invitation.Email,
                PasswordHash = hashing.Hash(password),
                IsActive = true,
                CreatedAt = now
            };

            var membership = new Membership
            {
                Id = Guid.NewGuid(),
                TenantId = invitation.TenantId,
                UserId = user.Id,
                Status = PlatformStatuses.Active,
                CreatedAt = now
            };

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Users.Add(user);
            database.Memberships.Add(membership);
            database.Entry(invitation).CurrentValues.SetValues(invitation with { ConsumedAt = now });
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = invitation.TenantId,
                ActorUserId = user.Id,
                ScopeType = SessionClaims.TenantScope,
                ScopeId = invitation.TenantId,
                Action = "invitation.accepted",
                EntityType = "Invitation",
                EntityId = invitation.Id,
                AfterJson = JsonSerializer.Serialize(new { invitation.Email }),
                CorrelationId = http.TraceIdentifier,
                OccurredAt = now
            });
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
                [],
                user.IsActive,
                membership.CreatedAt,
                user.FailedAttempts,
                user.LockedUntil));
        }
    }
}
