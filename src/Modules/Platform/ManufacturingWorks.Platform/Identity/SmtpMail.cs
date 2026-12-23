using System.Net;
using System.Net.Mail;

namespace ManufacturingWorks.Platform.Identity;

internal static class SmtpMail
{
    internal static async Task SendAsync(
        EmailOptions options,
        string email,
        string subject,
        string body,
        CancellationToken cancellationToken)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(options.FromAddress, options.FromName),
            Subject = subject,
            Body = body,
        };
        message.To.Add(email);

        using var client = new SmtpClient(options.SmtpHost, options.SmtpPort)
        {
            EnableSsl = options.SmtpPort == 587,
        };

        if (!string.IsNullOrWhiteSpace(options.SmtpUsername))
        {
            client.Credentials = new NetworkCredential(options.SmtpUsername, options.SmtpPassword);
        }

        await client.SendMailAsync(message, cancellationToken);
    }
}
