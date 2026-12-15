using System.Windows;
using FindHistory.Localization;

namespace FindHistory;

public partial class ItemDetailsWindow : Window
{
    public ItemDetailsWindow(string title, string report)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => FindHistory.Services.ThemeManager.ApplyWindowChrome(this);
        Title = title;
        ReportTextBox.Text = report;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(ReportTextBox.Text))
            {
                System.Windows.Clipboard.SetText(ReportTextBox.Text);
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                LocalizationManager.Instance.Translate(
                    $"상세 정보를 클립보드에 복사하지 못했습니다.\n\n{ex.Message}"),
                LocalizationManager.Instance.Translate("복사 실패"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
