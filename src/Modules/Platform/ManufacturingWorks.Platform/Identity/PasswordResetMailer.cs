using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Identity;

public interface IPasswordResetMailer
{
    Task<bool> SendAsync(string email, string token, DateTimeOffset expiresAt, CancellationToken cancellationToken);
}

internal sealed class SmtpPasswordResetMailer(
    EmailOptions options,
    ILogger<SmtpPasswordResetMailer> logger) : IPasswordResetMailer
{
    public async Task<bool> SendAsync(
        string email,
        string token,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            logger.LogWarning(
                "Password reset token for {Email}: {Token} (expires {ExpiresAt:O}).",
                email,
                token,
                expiresAt);
            return false;
        }

        var signInUrl = $"{options.WebBaseUrl.TrimEnd('/')}/sign-in";
        var body = $"""
            A password reset was requested for your ManufacturingWorks account.

            Enter this reset token on the sign-in page within one hour (until {expiresAt:yyyy-MM-dd HH:mm} UTC):
            {token}

            Sign in: {signInUrl}

            If you did not request this reset, ignore this message.
            """;

        await SmtpMail.SendAsync(
            options,
            email,
            "Reset your ManufacturingWorks password",
            body,
            cancellationToken);

        return true;
    }
}
