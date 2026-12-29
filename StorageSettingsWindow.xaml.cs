using System.Windows;
using System.Windows.Controls;
using FindHistory.Localization;
using FindHistory.ViewModels;
using Forms = System.Windows.Forms;

namespace FindHistory;

public partial class StorageSettingsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public StorageSettingsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        SourceInitialized += (_, _) => FindHistory.Services.ThemeManager.ApplyWindowChrome(this);
        Loaded += async (_, _) => await _viewModel.RefreshStorageStatisticsAsync();
    }

    private async void OnMoveDatabaseClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = T("FindHistory 데이터베이스를 옮길 폴더를 선택하세요."),
            UseDescriptionForTitle = true,
            InitialDirectory = _viewModel.DatabaseDirectory,
            ShowNewFolderButton = true
        };

        if (dialog.ShowDialog() != Forms.DialogResult.OK)
        {
            return;
        }

        var targetPath = Path.Combine(dialog.SelectedPath, "findhistory.db");
        if (File.Exists(targetPath))
        {
            System.Windows.MessageBox.Show(
                T("선택한 폴더에 findhistory.db가 이미 있습니다.\n'기존 DB 사용'으로 해당 파일을 선택해 주세요."),
                T("데이터베이스가 이미 있음"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var movePrompt = LocalizationManager.Instance.Format(
            "현재 기록을 다음 위치로 이동합니다.\n\n{0}\n\n계속할까요?",
            "Move current history to this location:\n\n{0}\n\nContinue?", targetPath);
        var answer = System.Windows.MessageBox.Show(
            movePrompt, T("데이터베이스 이동"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        IsEnabled = false;
        var succeeded = false;
        try
        {
            succeeded = await _viewModel.MoveDatabaseAsync(dialog.SelectedPath);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(T($"데이터베이스 이동 중 오류가 발생했습니다.\n\n{ex.Message}"),
                T("DB 이동 실패"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
        }
        if (succeeded)
        {
            System.Windows.MessageBox.Show(T("기존 기록을 새 위치로 이동했습니다."), T("이동 완료"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void OnUseDatabaseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("사용할 FindHistory 데이터베이스 선택"),
            Filter = T("SQLite 데이터베이스 (*.db)|*.db|모든 파일 (*.*)|*.*"),
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = _viewModel.DatabaseDirectory
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        IsEnabled = false;
        var succeeded = false;
        string? operationError = null;
        try
        {
            succeeded = await _viewModel.UseDatabaseAsync(dialog.FileName);
        }
        catch (Exception ex)
        {
            operationError = ex.Message;
        }
        finally
        {
            IsEnabled = true;
        }
        if (operationError is not null)
        {
            System.Windows.MessageBox.Show(T($"데이터베이스 전환 중 오류가 발생했습니다.\n\n{operationError}"),
                T("DB 열기 실패"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else if (!succeeded)
        {
            System.Windows.MessageBox.Show(T("선택한 파일을 FindHistory DB로 열 수 없습니다."), T("DB 열기 실패"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnBackupClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = T("FindHistory 데이터베이스 백업 저장"),
            Filter = T("FindHistory 백업 (*.fhbackup)|*.fhbackup|SQLite 데이터베이스 (*.db)|*.db"),
            DefaultExt = ".fhbackup",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = _viewModel.DatabaseDirectory,
            FileName = $"FindHistory-backup-{DateTime.Now:yyyyMMdd-HHmmss}.fhbackup"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        IsEnabled = false;
        try
        {
            if (await _viewModel.BackupDatabaseAsync(dialog.FileName))
            {
                System.Windows.MessageBox.Show(LocalizationManager.Instance.Format(
                        "백업을 저장했습니다.\n\n{0}", "Backup saved.\n\n{0}", dialog.FileName),
                    T("백업 완료"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                System.Windows.MessageBox.Show(_viewModel.StatusText, T("백업 실패"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("복원할 FindHistory 백업 선택"),
            Filter = T("FindHistory 및 SQLite 백업 (*.fhbackup;*.db)|*.fhbackup;*.db|모든 파일 (*.*)|*.*"),
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = _viewModel.DatabaseDirectory
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            T("선택한 백업의 기록으로 현재 데이터베이스를 교체합니다.\n" +
              "현재 DB는 복원 전 안전 사본으로 자동 보관됩니다.\n\n계속할까요?"),
            T("데이터베이스 복원"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        IsEnabled = false;
        try
        {
            var safetyPath = await _viewModel.RestoreDatabaseAsync(dialog.FileName);
            if (safetyPath is not null)
            {
                System.Windows.MessageBox.Show(LocalizationManager.Instance.Format(
                        "백업 복원을 완료했습니다.\n\n복원 전 DB 사본:\n{0}",
                        "Backup restored.\n\nPrevious database copy:\n{0}", safetyPath),
                    T("복원 완료"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                System.Windows.MessageBox.Show(_viewModel.StatusText, T("복원 실패"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnExportCsvClick(object sender, RoutedEventArgs e) => await ExportAsync("csv");

    private async void OnExportJsonClick(object sender, RoutedEventArgs e) => await ExportAsync("json");

    private async void OnExportResultsCsvClick(object sender, RoutedEventArgs e) =>
        await ExportAsync("csv", currentResultsOnly: true);

    private async void OnExportResultsJsonClick(object sender, RoutedEventArgs e) =>
        await ExportAsync("json", currentResultsOnly: true);

    private async Task ExportAsync(string format, bool currentResultsOnly = false)
    {
        var isCsv = format.Equals("csv", StringComparison.OrdinalIgnoreCase);
        var extension = isCsv ? ".csv" : ".json";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = T(currentResultsOnly
                ? isCsv ? "현재 검색 조건으로 CSV 내보내기" : "현재 검색 조건으로 JSON 내보내기"
                : isCsv ? "전체 기록을 CSV로 내보내기" : "전체 기록을 JSON으로 내보내기"),
            Filter = T(currentResultsOnly
                ? isCsv ? "현재 결과 CSV 파일 (*.csv)|*.csv" : "현재 결과 JSON 파일 (*.json)|*.json"
                : isCsv ? "CSV 파일 (*.csv)|*.csv" : "JSON 파일 (*.json)|*.json"),
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = _viewModel.DatabaseDirectory,
            FileName = $"FindHistory-{(currentResultsOnly ? "search-results" : "export")}-{DateTime.Now:yyyyMMdd-HHmmss}{extension}"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        IsEnabled = false;
        try
        {
            var succeeded = currentResultsOnly
                ? await _viewModel.ExportCurrentResultsAsync(dialog.FileName, format)
                : await _viewModel.ExportDatabaseAsync(dialog.FileName, format);
            if (succeeded)
            {
                var completionMessage = currentResultsOnly
                    ? LocalizationManager.Instance.Format(
                        "현재 검색 조건의 전체 기록을 내보냈습니다.\n날짜를 선택하면 해당 기간의 열기 이력만 포함합니다.\n\n{0}",
                        "Exported all history matching current filters.\nWith a date filter, only events in that range are included.\n\n{0}", dialog.FileName)
                    : LocalizationManager.Instance.Format(
                        "전체 기록을 내보냈습니다.\n\n{0}", "History exported.\n\n{0}", dialog.FileName);
                System.Windows.MessageBox.Show(completionMessage,
                    T("내보내기 완료"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                System.Windows.MessageBox.Show(_viewModel.StatusText, T("내보내기 실패"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void OnCopyDatabasePathClick(object sender, RoutedEventArgs e) =>
        _viewModel.CopyDatabasePath();

    private void OnOpenFolderClick(object sender, RoutedEventArgs e) => _viewModel.OpenDatabaseFolder();

    private void OnOpenSettingsFolderClick(object sender, RoutedEventArgs e) =>
        _viewModel.OpenSettingsFolder();

    private void OnOpenRecoveredSettingsBackupClick(object sender, RoutedEventArgs e) =>
        _viewModel.RevealRecoveredSettingsBackup();

    private async void OnAddExcludedFolderClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = T("기록에서 제외할 폴더를 선택하세요."), UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
        IsEnabled = false;
        try
        {
            if (!await _viewModel.AddExcludedFolderAsync(dialog.SelectedPath))
                System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("제외 폴더"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    private void OnExcludedFolderSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveExcludedFolderButton.IsEnabled = ExcludedFolderList.SelectedItem is string;

    private async void OnRemoveExcludedFolderClick(object sender, RoutedEventArgs e)
    {
        if (ExcludedFolderList.SelectedItem is not string path) return;
        IsEnabled = false;
        try
        {
            if (!await _viewModel.RemoveExcludedFolderAsync(path))
                System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("제외 폴더"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
            RemoveExcludedFolderButton.IsEnabled = ExcludedFolderList.SelectedItem is string;
        }
    }

    private async void OnRefreshStorageClick(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        try { await _viewModel.RefreshStorageStatisticsAsync(); }
        finally { IsEnabled = true; }
    }

    private async void OnCompactClick(object sender, RoutedEventArgs e)
    {
        var databasePath = _viewModel.DatabasePath;
        var message = LocalizationManager.Instance.Format(
            "다음 DB의 빈 공간을 정리합니다. 기록과 원본 파일은 삭제하지 않습니다.\n\n{0}\n\n작업 중 검색과 수집은 대기합니다. 추가 디스크 공간이 필요할 수 있습니다. 계속할까요?",
            "Reclaim free space in this database. History and original files will not be deleted.\n\n{0}\n\nSearch and capture will wait during compaction. Extra disk space may be required. Continue?",
            databasePath);
        if (System.Windows.MessageBox.Show(this, message, T("공간 정리"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        IsEnabled = false;
        try
        {
            var succeeded = await _viewModel.CompactDatabaseAsync(databasePath);
            System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("공간 정리"),
                MessageBoxButton.OK, succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    private async void OnEnableEncryptionClick(object sender, RoutedEventArgs e)
    {
        var answer = System.Windows.MessageBox.Show(
            this,
            T("현재 DB를 SQLCipher로 암호화합니다.\n" +
              "DB 파일 전체를 다시 작성하며 작업 중 검색과 수집은 대기합니다.\n" +
              "암호화 키는 Windows DPAPI로 보호되어 같은 Windows 사용자 계정에서만 열 수 있습니다.\n" +
              "CSV·JSON 내보내기는 평문으로 저장됩니다.\n\n계속할까요?"),
            T("DB 암호화"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        IsEnabled = false;
        try
        {
            var succeeded = await _viewModel.EnableDatabaseEncryptionAsync();
            System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("DB 암호화"),
                MessageBoxButton.OK, succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnDisableEncryptionClick(object sender, RoutedEventArgs e)
    {
        var answer = System.Windows.MessageBox.Show(
            this,
            T("DB 암호화를 해제하고 DB 파일을 평문으로 다시 작성합니다.\n" +
              "이전에 만든 암호화 백업은 더 이상 복원할 수 없습니다.\n\n계속할까요?"),
            T("DB 암호화"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        IsEnabled = false;
        try
        {
            var succeeded = await _viewModel.DisableDatabaseEncryptionAsync();
            System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("DB 암호화"),
                MessageBoxButton.OK, succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnApplyRetentionClick(object sender, RoutedEventArgs e)
    {
        var answer = System.Windows.MessageBox.Show(
            this,
            T("현재 자동 보존 기준으로 오래된 기록을 지금 정리합니다.\n" +
              "기준을 넘은 항목은 모든 열기 이력과 함께 삭제되며 되돌릴 수 없습니다.\n\n계속할까요?"),
            T("자동 보존"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        IsEnabled = false;
        try
        {
            var succeeded = await _viewModel.ApplyAutoRetentionAsync();
            System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("자동 보존"),
                MessageBoxButton.OK, succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void OnOpenAutoBackupFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_viewModel.AutoBackupDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "explorer.exe", $"\"{_viewModel.AutoBackupDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, T("데이터 저장소"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsUpdateBusy)
        {
            return;
        }
        IsEnabled = false;
        try
        {
            await _viewModel.CheckForUpdatesAsync();
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnDownloadUpdateClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsUpdateAvailable || _viewModel.IsUpdateBusy)
        {
            return;
        }
        var version = _viewModel.AvailableUpdateVersion ?? string.Empty;
        var message = LocalizationManager.Instance.Format(
            "업데이트 v{0}을(를) 다운로드하고 SHA-256을 확인한 뒤 업데이트 폴더에 저장합니다.\n\n계속할까요?",
            "Download update v{0}, verify its SHA-256 checksum, and save it to the updates folder.\n\nContinue?",
            version);
        if (System.Windows.MessageBox.Show(this, message, T("업데이트 다운로드"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        await _viewModel.DownloadUpdateAsync();
    }

    private void OnCancelUpdateClick(object sender, RoutedEventArgs e) => _viewModel.CancelUpdateDownload();

    private void OnOpenReleasePageClick(object sender, RoutedEventArgs e)
    {
        var url = _viewModel.UpdateReleasePageUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                LocalizationManager.Instance.Format(
                    "릴리스 페이지를 열지 못했습니다: {0}",
                    "Could not open the release page: {0}", ex.Message),
                T("릴리스 페이지 열기"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnExportSettingsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = T("FindHistory 설정 내보내기"),
            Filter = T("FindHistory 설정 (*.fhsettings)|*.fhsettings|JSON 파일 (*.json)|*.json"),
            DefaultExt = ".fhsettings",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"FindHistory-settings-{DateTime.Now:yyyyMMdd-HHmmss}.fhsettings"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        if (_viewModel.ExportSettings(dialog.FileName))
        {
            System.Windows.MessageBox.Show(this, LocalizationManager.Instance.Format(
                    "설정을 내보냈습니다.\n\n{0}", "Settings exported.\n\n{0}", dialog.FileName),
                T("설정 내보내기 완료"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("설정 내보내기"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnImportSettingsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("FindHistory 설정 가져오기"),
            Filter = T("FindHistory 설정 (*.fhsettings)|*.fhsettings|JSON 파일 (*.json)|*.json"),
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        var confirmed = System.Windows.MessageBox.Show(this,
            T("설정을 가져오면 저장 검색·프로젝트·제외 폴더·테마·언어·자동 백업/보존·최근 검색어 설정이 바뀝니다. 현재 DB 경로는 유지됩니다.\n\n계속할까요?"),
            T("설정 가져오기"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirmed != MessageBoxResult.Yes)
        {
            return;
        }
        IsEnabled = false;
        try
        {
            if (await _viewModel.ImportSettingsAsync(dialog.FileName))
            {
                System.Windows.MessageBox.Show(this,
                    T("설정을 가져와 적용했습니다."),
                    T("설정 가져오기 완료"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                System.Windows.MessageBox.Show(this, _viewModel.StatusText, T("설정 가져오기"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void OnOpenUpdateFolderClick(object sender, RoutedEventArgs e)
    {
        var installerPath = _viewModel.DownloadedUpdatePath;
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
        {
            System.Windows.MessageBox.Show(T("업데이트 설치 프로그램을 찾을 수 없습니다."), T("업데이트"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "explorer.exe", $"/select,\"{installerPath}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                LocalizationManager.Instance.Format(
                    "업데이트 폴더를 열지 못했습니다: {0}",
                    "Could not open the updates folder: {0}", ex.Message),
                T("업데이트"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string T(string text) => LocalizationManager.Instance.Translate(text);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    internal void PrepareBottomScreenshot()
    {
        UpdateLayout();
        SettingsScrollViewer.ScrollToBottom();
        UpdateLayout();
    }

    internal void PrepareAutoRetentionScreenshot()
    {
        UpdateLayout();
        AutoRetentionCard.BringIntoView();
        UpdateLayout();
    }

    internal void PrepareEncryptionScreenshot()
    {
        UpdateLayout();
        DatabaseEncryptionCard.BringIntoView();
        UpdateLayout();
    }

    internal void PrepareUpdatesScreenshot()
    {
        UpdateLayout();
        if (SettingsScrollViewer.Content is UIElement content)
        {
            var point = UpdateCard.TranslatePoint(new System.Windows.Point(0, 0), content);
            SettingsScrollViewer.ScrollToVerticalOffset(Math.Max(0, point.Y - 12));
        }
        UpdateLayout();
    }
}
