using FindHistory.Models;

namespace FindHistory.Services;

/// <summary>
/// Runs several local history collectors in order. Collectors are expected to treat an
/// unreadable artifact as empty; an unexpected exception still reaches the monitor so
/// it can be reported without hiding a broken source.
/// </summary>
public sealed class CompositeHistorySourceCollector : IHistorySourceCollector
{
    private readonly IReadOnlyList<IHistorySourceCollector> _collectors;

    public CompositeHistorySourceCollector(params IHistorySourceCollector[] collectors)
    {
        _collectors = collectors;
    }

    public IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default)
    {
        var results = new List<RecentItemCandidate>();
        foreach (var collector in _collectors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.AddRange(collector.Collect(cancellationToken));
        }

        return results;
    }
}
