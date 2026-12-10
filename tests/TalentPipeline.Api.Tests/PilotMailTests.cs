using Microsoft.Extensions.Options;
using MimeKit;
using TalentPipeline.Notifications;

namespace TalentPipeline.Api.Tests;

public sealed class PilotMailTests
{
    [Fact]
    public async Task MailKit_sender_writes_a_plain_text_message_to_the_pickup_directory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "talent-pilot-mail-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sentAt = new DateTimeOffset(2026, 3, 4, 15, 30, 45, 123, TimeSpan.Zero);
            var sender = new MailKitPilotMailSender(Options.Create(new PilotMailOptions { PickupDirectory = directory }),
                new FixedClock(sentAt));

            await sender.SendAsync(new PilotMail("mentor@example.test", "Reset your password", "Use https://localhost/x"),
                CancellationToken.None);

            var file = Assert.Single(Directory.GetFiles(directory, "*.eml"));
            // Files sort by the pilot clock's send time.
            Assert.StartsWith("20260304153045123-", Path.GetFileName(file));
            var message = await MimeMessage.LoadAsync(file);
            Assert.Equal("mentor@example.test", Assert.Single(message.To.Mailboxes).Address);
            Assert.Equal("no-reply@talent-pilot.test", Assert.Single(message.From.Mailboxes).Address);
            Assert.Equal("Reset your password", message.Subject);
            Assert.Contains("https://localhost/x", message.TextBody);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
