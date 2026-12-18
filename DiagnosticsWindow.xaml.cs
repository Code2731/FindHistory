using System.Windows;
using FindHistory.Localization;
using FindHistory.ViewModels;

namespace FindHistory;

public partial class DiagnosticsWindow : Window
{
    private readonly MainViewModel _viewModel;
    private Task? _refreshTask;
    private bool _recoveryBusy;

    public DiagnosticsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        SourceInitialized += (_, _) => FindHistory.Services.ThemeManager.ApplyWindowChrome(this);
        UpdateRecoveryButtons();
    }

    private void UpdateRecoveryButtons()
    {
        IntegrityButton.IsEnabled = !_recoveryBusy;
        RebuildIndexButton.IsEnabled = !_recoveryBusy;
    }

    private async void OnIntegrityCheckClick(object sender, RoutedEventArgs e)
    {
        if (_recoveryBusy)
        {
            return;
        }

        _recoveryBusy = true;
        UpdateRecoveryButtons();
        RecoveryStatusText.Text = LocalizationManager.Instance.Translate("DB 무결성을 검사하는 중…");
        try
        {
            RecoveryStatusText.Text = await _viewModel.CheckDatabaseIntegrityAsync();
        }
        finally
        {
            _recoveryBusy = false;
            UpdateRecoveryButtons();
        }
    }

    private async void OnRebuildSearchIndexClick(object sender, RoutedEventArgs e)
    {
        if (_recoveryBusy)
        {
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            this,
            LocalizationManager.Instance.Translate(
                "검색 인덱스를 DB 기록에서 다시 만듭니다.\n" +
                "기록과 원본 파일은 삭제하지 않으며, 인덱스 크기에 따라 시간이 걸릴 수 있습니다.\n\n계속할까요?"),
            LocalizationManager.Instance.Translate("검색 인덱스 재구축"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        _recoveryBusy = true;
        UpdateRecoveryButtons();
        RecoveryStatusText.Text = LocalizationManager.Instance.Translate("검색 인덱스를 재구축하는 중…");
        try
        {
            RecoveryStatusText.Text = await _viewModel.RebuildSearchIndexAsync();
        }
        finally
        {
            _recoveryBusy = false;
            UpdateRecoveryButtons();
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e) => await RefreshReportAsync();

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshReportAsync();

    private async void OnMaskSensitivePathsClick(object sender, RoutedEventArgs e) =>
        await RefreshReportAsync();

    internal Task RefreshReportAsync()
    {
        if (_refreshTask is { IsCompleted: false })
        {
            return _refreshTask;
        }

        _refreshTask = RefreshReportCoreAsync();
        return _refreshTask;
    }

    private async Task RefreshReportCoreAsync()
    {
        RefreshButton.IsEnabled = false;
        try
        {
            ReportTextBox.Text = await _viewModel.BuildDiagnosticsReportAsync(
                maskSensitivePaths: MaskSensitivePathsCheckBox.IsChecked == true);
            ReportTextBox.ScrollToHome();
        }
        catch (Exception ex)
        {
            ReportTextBox.Text = LocalizationManager.Instance.Translate(
                $"진단 정보를 불러오지 못했습니다.\n\n{ex.Message}");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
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
                    $"진단 정보를 클립보드에 복사하지 못했습니다.\n\n{ex.Message}"),
                LocalizationManager.Instance.Translate("복사 실패"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnOpenLogFolderClick(object sender, RoutedEventArgs e) => _viewModel.OpenLogFolder();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
