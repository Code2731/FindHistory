using System.Windows;
using FindHistory.Localization;
using FindHistory.Services;

namespace FindHistory;

public partial class ItemDetailsWindow : Window
{
    private bool _savingReport;

    public ItemDetailsWindow(string title, string report)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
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

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_savingReport || string.IsNullOrWhiteSpace(ReportTextBox.Text))
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = LocalizationManager.Instance.Translate("항목 상세 저장"),
            Filter = LocalizationManager.Instance.Translate(
                "텍스트 파일 (*.txt)|*.txt|모든 파일 (*.*)|*.*"),
            DefaultExt = ".txt",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"FindHistory-item-details-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _savingReport = true;
        SaveReportButton.IsEnabled = false;
        try
        {
            await TextReportFile.WriteAtomicAsync(dialog.FileName, ReportTextBox.Text);
            if (!IsLoaded)
            {
                return;
            }
            System.Windows.MessageBox.Show(
                this,
                LocalizationManager.Instance.Format(
                    "상세 정보를 저장했습니다.\n\n{0}",
                    "Item details saved.\n\n{0}",
                    dialog.FileName),
                LocalizationManager.Instance.Translate("항목 상세 저장"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                System.Windows.MessageBox.Show(
                    this,
                    LocalizationManager.Instance.Format(
                        "상세 정보를 저장하지 못했습니다.\n\n{0}",
                        "Could not save item details.\n\n{0}",
                        ex.Message),
                    LocalizationManager.Instance.Translate("항목 상세 저장"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            _savingReport = false;
            SaveReportButton.IsEnabled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
