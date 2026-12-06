using FindHistory.Models;

namespace FindHistory.Services;

/// <summary>
/// Supplies additional history observations from a Windows shell artifact.
/// Implementations must stay local and must not throw on malformed files.
/// </summary>
public interface IHistorySourceCollector
{
    IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default);
}
