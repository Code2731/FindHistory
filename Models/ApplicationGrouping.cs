using System.ComponentModel;
using System.Windows.Data;
using FindHistory.Localization;

namespace FindHistory.Models;

public static class ApplicationGrouping
{
    public static string GetGroupName(string? applicationName) =>
        string.IsNullOrWhiteSpace(applicationName)
            ? LocalizationManager.Instance.Translate("앱 없음")
            : applicationName;

    public static ICollectionView CreateView(IReadOnlyList<RecentItem> items, bool enabled)
    {
        var view = new ListCollectionView(items.ToList());
        if (enabled)
        {
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RecentItem.ApplicationGroupName))
            {
                StringComparison = StringComparison.OrdinalIgnoreCase
            });
        }
        return view;
    }
}
