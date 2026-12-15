using System.Windows;
using FindHistory.Localization;
using FindHistory.Models;

namespace FindHistory;

public enum HistoryDeleteScope
{
    SelectedItem,
    CurrentFilter
}

public partial class HistoryDeleteWindow : Window
{
    private static LocalizationManager Localization => LocalizationManager.Instance;
    private readonly string? _dateRangeWarning;

    public HistoryDeleteScope Scope { get; private set; } = HistoryDeleteScope.SelectedItem;

    public HistoryDeleteWindow(
        RecentItem? selectedItem,
        bool hasActiveFilter,
        long filteredItemCount,
        string filterSummary,
        string? dateRangeWarning = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => FindHistory.Services.ThemeManager.ApplyWindowChrome(this);
        _dateRangeWarning = dateRangeWarning;
        DateRangeWarningText.Text = dateRangeWarning ?? string.Empty;

        var canDeleteSelected = selectedItem is not null;
        var canDeleteFiltered = hasActiveFilter && filteredItemCount > 0;

        SelectedItemRadio.IsEnabled = canDeleteSelected;
        FilterRadio.IsEnabled = canDeleteFiltered;
        SelectedItemText.Text = canDeleteSelected
            ? selectedItem!.DisplayName
            : Localization.Translate("선택한 항목이 없습니다.");
        FilterSummaryText.Text = hasActiveFilter
            ? filterSummary
            : Localization.Translate("현재 검색 조건이 없습니다.");
        FilterCountText.Text = hasActiveFilter && filteredItemCount > 0
            ? Localization.Format(
                "{0:N0}개 항목과 모든 열기 이력을 삭제합니다.",
                "Delete {0:N0} items and all of their open events.",
                filteredItemCount)
            : Localization.Translate("현재 검색 조건에 맞는 기록이 없습니다.");
        FilterCountText.Visibility = hasActiveFilter ? Visibility.Visible : Visibility.Collapsed;

        if (canDeleteSelected)
        {
            SelectedItemRadio.IsChecked = true;
            Scope = HistoryDeleteScope.SelectedItem;
        }
        else if (canDeleteFiltered)
        {
            FilterRadio.IsChecked = true;
            Scope = HistoryDeleteScope.CurrentFilter;
        }

        UpdateDateRangeWarning();
        UpdateDeleteButton();
    }

    private void OnScopeChanged(object sender, RoutedEventArgs e)
    {
        if (SelectedItemRadio.IsChecked == true)
        {
            Scope = HistoryDeleteScope.SelectedItem;
        }
        else if (FilterRadio.IsChecked == true)
        {
            Scope = HistoryDeleteScope.CurrentFilter;
        }

        UpdateDateRangeWarning();
        UpdateDeleteButton();
    }

    private void UpdateDateRangeWarning()
    {
        DateRangeWarningText.Visibility =
            Scope == HistoryDeleteScope.CurrentFilter && !string.IsNullOrWhiteSpace(_dateRangeWarning)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void OnConfirmChanged(object sender, RoutedEventArgs e) => UpdateDeleteButton();

    private void UpdateDeleteButton()
    {
        var hasScope = (Scope == HistoryDeleteScope.SelectedItem && SelectedItemRadio.IsEnabled) ||
                       (Scope == HistoryDeleteScope.CurrentFilter && FilterRadio.IsEnabled);
        DeleteButton.IsEnabled = ConfirmCheck.IsChecked == true && hasScope;
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (!DeleteButton.IsEnabled)
        {
            return;
        }

        DialogResult = true;
    }
}
