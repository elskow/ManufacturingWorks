using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Identity;

public sealed record PasswordResetRequest(string? Email);

public static class PasswordResetRequestEndpoint
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    public static async Task<IResult> Handle(
        PasswordResetRequest? request,
        PlatformDbContext database,
        IPasswordResetMailer mailer,
        ILoggerFactory loggerFactory,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Email))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An email address is required.",
                new Dictionary<string, string> { ["email"] = "An email address is required." });
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var user = await database.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Email.ToLower() == email && x.IsActive, cancellationToken);

        if (user is null)
        {
            return Results.StatusCode(StatusCodes.Status202Accepted);
        }

        var now = DateTimeOffset.UtcNow;
        var token = TokenIssuer.CreateOpaqueToken();
        var resetToken = new PasswordResetToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = TokenIssuer.HashOpaqueToken(token),
            CreatedAt = now,
            ExpiresAt = now + TokenLifetime,
            RequestedByIp = http.Connection.RemoteIpAddress?.ToString(),
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.PasswordResetTokens
            .Where(x => x.UserId == user.Id && x.ConsumedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.ConsumedAt, now),
                cancellationToken);
        database.PasswordResetTokens.Add(resetToken);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        }

        try
        {
            await mailer.SendAsync(user.Email, token, resetToken.ExpiresAt, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            loggerFactory.CreateLogger("PasswordReset").LogWarning(exception, "Password reset email to {Email} failed.", user.Email);
        }

        return Results.StatusCode(StatusCodes.Status202Accepted);
    }
}
