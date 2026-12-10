using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace TalentPipeline.Notifications;

public sealed record PilotMail(string To, string Subject, string Body);

public interface IPilotMailSender
{
    Task SendAsync(PilotMail message, CancellationToken cancellationToken);
}

public sealed class PilotMailOptions
{
    // Mailpit's SMTP listener is the pilot test inbox.
    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 1025;

    public string From { get; set; } = "Talent Pipeline <no-reply@talent-pilot.test>";

    // When set, messages are written here as .eml files instead of sent over SMTP.
    public string? PickupDirectory { get; set; }
}

public sealed class MailKitPilotMailSender(IOptions<PilotMailOptions> options, TimeProvider clock) : IPilotMailSender
{
    public async Task SendAsync(PilotMail message, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(settings.From));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.Body };

        if (!string.IsNullOrWhiteSpace(settings.PickupDirectory))
        {
            Directory.CreateDirectory(settings.PickupDirectory);
            var path = Path.Combine(settings.PickupDirectory, $"{clock.GetUtcNow():yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.eml");
            // Write under a temporary name and rename, so readers of *.eml never see a partly written message.
            var partial = path + ".partial";
            await mime.WriteToAsync(partial, cancellationToken);
            File.Move(partial, path);
            return;
        }

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(settings.Host, settings.Port, SecureSocketOptions.None, cancellationToken);
        await smtp.SendAsync(mime, cancellationToken);
        await smtp.DisconnectAsync(quit: true, cancellationToken);
    }
}
