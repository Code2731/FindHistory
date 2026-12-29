using FindHistory.Services;

internal static class SingleInstanceActivationTests
{
    public static async Task RunAsync()
    {
        var eventName = $"FindHistory.ActivateTest.{Guid.NewGuid():N}";
        Check(!SingleInstanceActivation.Signal(eventName),
            "Signaling a missing activation listener reported success.");
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var listener = new SingleInstanceActivation(eventName,
                   () => activated.TrySetResult()))
        {
            Check(SingleInstanceActivation.Signal(eventName),
                "Second instance could not signal the running instance.");
            await activated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Check(!SingleInstanceActivation.Signal(eventName),
            "Signal succeeded after the activation listener was disposed.");

        var secondEventName = $"FindHistory.ActivateTest.{Guid.NewGuid():N}";
        var callbacks = 0;
        using (new SingleInstanceActivation(secondEventName, () => Interlocked.Increment(ref callbacks)))
        {
            for (var index = 0; index < 5; index++)
            {
                Check(SingleInstanceActivation.Signal(secondEventName),
                    $"Activation signal {index + 1} failed.");
            }
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref callbacks) < 5 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }
            Check(Volatile.Read(ref callbacks) == 5,
                "Repeated rapid activation signals were not all delivered.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
