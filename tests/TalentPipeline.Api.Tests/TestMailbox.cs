using System.Collections.Concurrent;
using TalentPipeline.Notifications;

namespace TalentPipeline.Api.Tests;

// Captures outgoing pilot mail so tests never depend on Mailpit.
internal sealed class TestMailbox : IPilotMailSender
{
    private readonly ConcurrentQueue<PilotMail> messages = new();
    private volatile TaskCompletionSource held = Released();

    public async Task SendAsync(PilotMail message, CancellationToken cancellationToken)
    {
        await held.Task.WaitAsync(cancellationToken);
        messages.Enqueue(message);
    }

    public IReadOnlyList<PilotMail> All => messages.ToList();

    public IReadOnlyList<PilotMail> To(string address) =>
        messages.Where(message => string.Equals(message.To, address, StringComparison.OrdinalIgnoreCase)).ToList();

    // Mail sent after the response (by a background job) arrives a moment later.
    public async Task<IReadOnlyList<PilotMail>> WaitForAsync(string address)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (To(address).Count == 0)
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        return To(address);
    }

    // Holds every send until the returned action runs, like a slow mail server.
    public Action Hold()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        held = gate;
        return () =>
        {
            held = Released();
            gate.TrySetResult();
        };
    }

    private static TaskCompletionSource Released()
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        released.SetResult();
        return released;
    }
}
