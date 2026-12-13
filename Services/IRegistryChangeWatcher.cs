namespace FindHistory.Services;

/// <summary>
/// Watches a registry key for changes without polling. Implementations must treat a
/// missing or unreadable key as a recoverable condition and keep running until disposed.
/// </summary>
public interface IRegistryChangeWatcher : IDisposable
{
    event EventHandler? Changed;

    bool IsActive { get; }

    void Start();
}
