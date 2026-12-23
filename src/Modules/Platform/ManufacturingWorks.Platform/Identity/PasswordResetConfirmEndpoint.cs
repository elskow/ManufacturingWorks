using ManufacturingWorks.Platform.Access;
using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

public sealed record PasswordResetConfirmRequest(string? Email, string? Token, string? NewPassword);

public static class PasswordResetConfirmEndpoint
{
    public static async Task<IResult> Handle(
        PasswordResetConfirmRequest? request,
        PlatformDbContext database,
        PasswordHashing hashing,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.Email)
            || string.IsNullOrWhiteSpace(request.Token))
        {
            throw InvalidToken();
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;
        var user = await database.Users
            .FirstOrDefaultAsync(x => x.Email.ToLower() == email && x.IsActive, cancellationToken);

        if (user is null)
        {
            throw InvalidToken();
        }

        var tokenHash = TokenIssuer.HashOpaqueToken(request.Token.Trim());
        var resetToken = await database.PasswordResetTokens
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == user.Id && x.TokenHash == tokenHash, cancellationToken);

        if (resetToken is null || resetToken.ConsumedAt is not null || resetToken.ExpiresAt <= now)
        {
            throw InvalidToken();
        }

        var password = PasswordPolicy.Validate(request.NewPassword, "newPassword");
        var updated = user with { PasswordHash = hashing.Hash(password) };
        var tenantIds = await database.Memberships
            .AsNoTracking()
            .Where(x => x.UserId == user.Id)
            .Select(x => x.TenantId)
            .Distinct()
            .ToListAsync(cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var consumed = await database.PasswordResetTokens
            .Where(x => x.Id == resetToken.Id && x.ConsumedAt == null && x.ExpiresAt > now)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.ConsumedAt, now),
                cancellationToken);

        if (consumed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw InvalidToken();
        }

        database.Entry(user).CurrentValues.SetValues(updated);
        var revokedSessionIds = await AccessSupport.RevokeUserSessions(database, user.Id, now, cancellationToken);
        AddAuditRecords(database, http, user, tenantIds, revokedSessionIds.Count, now);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.NoContent();
    }

    private static void AddAuditRecords(
        PlatformDbContext database,
        HttpContext http,
        AppUser user,
        IReadOnlyCollection<Guid> tenantIds,
        int revokedSessionCount,
        DateTimeOffset now)
    {
        var afterJson = AuditJson.Serialize(new
        {
            userId = user.Id,
            passwordChanged = true,
            revokedSessionCount,
        });

        if (tenantIds.Count == 0)
        {
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = null,
                ActorUserId = user.Id,
                ScopeType = "platform",
                ScopeId = null,
                Action = "password.reset",
                EntityType = "AppUser",
                EntityId = user.Id,
                AfterJson = afterJson,
                CorrelationId = http.TraceIdentifier,
                OccurredAt = now,
            });
            return;
        }

        foreach (var tenantId in tenantIds)
        {
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ActorUserId = user.Id,
                ScopeType = "tenant",
                ScopeId = tenantId,
                Action = "password.reset",
                EntityType = "AppUser",
                EntityId = user.Id,
                AfterJson = afterJson,
                CorrelationId = http.TraceIdentifier,
                OccurredAt = now,
            });
        }
    }

    private static Rejection InvalidToken() =>
        new(RejectionCodes.PLATFORM_PASSWORD_RESET_INVALID, "The password reset token is not valid or has expired.");
}
