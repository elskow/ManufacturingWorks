using ManufacturingWorks.Platform.Identity;

namespace ManufacturingWorks.Platform.Access;

internal interface IInvitationMailer
{
    Task<bool> SendAsync(string email, Guid invitationId, string token, DateTimeOffset expiresAt, CancellationToken cancellationToken);
}

internal sealed class SmtpInvitationMailer(EmailOptions options) : IInvitationMailer
{
    public async Task<bool> SendAsync(
        string email,
        Guid invitationId,
        string token,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return false;
        }

        var link = $"{options.WebBaseUrl.TrimEnd('/')}/accept-invitation?invitationId={invitationId}&token={Uri.EscapeDataString(token)}";
        var body = $"""
            You have been invited to join a ManufacturingWorks workspace.

            Accept the invitation within 7 days (until {expiresAt:yyyy-MM-dd HH:mm} UTC) by opening this link and choosing a password:
            {link}

            If you did not expect this invitation, ignore this message.
            """;

        await SmtpMail.SendAsync(
            options,
            email,
            "You have been invited to ManufacturingWorks",
            body,
            cancellationToken);
        return true;
    }
}
