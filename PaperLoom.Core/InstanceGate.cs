namespace PaperLoom.Core;

/// <summary>Keep instance ownership independent of the thread pool's asynchronous wait registration.</summary>
public sealed class InstanceGate : IDisposable
{
    private readonly Mutex _lifetime;
    private readonly EventWaitHandle _activation;
    private RegisteredWaitHandle? _registration;
    public bool IsPrimary { get; }

    public InstanceGate(string name = "PaperLoom.Activate.31D9DF37-0BA8-4D8A-AE88-A2E76A714974")
    {
        var options = new NamedWaitHandleOptions { CurrentSessionOnly = true, CurrentUserOnly = true };
        // Open the event first so a launch during startup can never miss the notification.
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Notify", options);
        _lifetime = new Mutex(false, name, options, out bool created);
        IsPrimary = created;
        if (!created) _activation.Set();
    }

    public void Listen(Action showRunning)
    {
        if (!IsPrimary || _registration is not null) throw new InvalidOperationException();
        _registration = ThreadPool.RegisterWaitForSingleObject(_activation,
            (_, _) => showRunning(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        _activation.Dispose();
        _lifetime.Dispose();
    }
}
