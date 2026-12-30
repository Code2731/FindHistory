using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;
using FindHistory.Services;
using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.ViewModels;

namespace FindHistory;

public partial class App : System.Windows.Application
{
    private readonly AppLogService _log = new();
    private RecentDatabase? _database;
    private RecentItemsMonitor? _monitor;
    private AutoBackupService? _autoBackup;
    private AutoRetentionService? _autoRetention;
    private FileExistenceMonitor? _existenceMonitor;
    private MainViewModel? _viewModel;
    private MainWindow? _window;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _trayOpenItem;
    private Forms.ToolStripMenuItem? _trayRefreshItem;
    private Forms.ToolStripMenuItem? _trayPauseItem;
    private Forms.ToolStripMenuItem? _trayDataStorageItem;
    private Forms.ToolStripMenuItem? _trayDiagnosticsItem;
    private Forms.ToolStripMenuItem? _trayExitItem;
    private System.Drawing.Icon? _trayApplicationIcon;
    private const string ActivationEventName = "FindHistory.ActivateInstance";
    private Mutex? _singleInstanceMutex;
    private SingleInstanceActivation? _instanceActivation;
    private bool _isScreenshotRun;
    private bool _isExiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterUnhandledExceptionLogging();
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        _log.Information($"FindHistory {GetType().Assembly.GetName().Version} starting.");

        var screenshotsEnabled =
            Environment.GetEnvironmentVariable("FINDHISTORY_ENABLE_SCREENSHOTS") == "1";
        var isScreenshotRun = _isScreenshotRun = screenshotsEnabled &&
                              (HasOutputArgument(e.Args, "--screenshot") ||
                               HasOutputArgument(e.Args, "--screenshot-settings") ||
                               HasOutputArgument(e.Args, "--screenshot-projects") ||
                               HasOutputArgument(e.Args, "--screenshot-diagnostics") ||
                               HasOutputArgument(e.Args, "--screenshot-item-details") ||
                               HasOutputArgument(e.Args, "--screenshot-inactive-selection") ||
                               HasOutputArgument(e.Args, "--screenshot-delete"));
        var mutexName = isScreenshotRun
            ? $"FindHistory.Isolated.{Environment.ProcessId}"
            : "FindHistory.SingleInstance";

        _singleInstanceMutex = new Mutex(initiallyOwned: true, mutexName,
            out var isFirstInstance);
        if (!isFirstInstance)
        {
            _log.Information("A second application instance was rejected.");
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            if (!isScreenshotRun)
            {
                SingleInstanceActivation.Signal(ActivationEventName);
            }
            await ExitApplicationAsync();
            return;
        }

        try
        {
            var screenshotSettingsIndex = isScreenshotRun
                ? Array.FindIndex(e.Args, arg => arg.Equals("--settings", StringComparison.OrdinalIgnoreCase))
                : -1;
            var settings = new AppSettingsService(
                screenshotSettingsIndex >= 0 && screenshotSettingsIndex + 1 < e.Args.Length
                    ? e.Args[screenshotSettingsIndex + 1] : null);
            if (settings.RecoveredFromCorruptSettings)
            {
                _log.Warning(settings.RecoveredSettingsBackupPath is null
                    ? "Settings file was invalid; started with default settings."
                    : "Settings file was invalid; preserved a local backup and started with default settings.");
            }
            LocalizationManager.Instance.SetLanguage(settings.Language);
            ThemeManager.Apply(settings.Theme);
            var databaseIndex = Array.FindIndex(e.Args,
                arg => arg.Equals("--database", StringComparison.OrdinalIgnoreCase));
            var databasePath = databaseIndex >= 0 && databaseIndex + 1 < e.Args.Length
                ? e.Args[databaseIndex + 1]
                : settings.DatabasePath;
            _database = new RecentDatabase(databasePath);
            await _database.InitializeAsync();

            _monitor = new RecentItemsMonitor(_database, new ShortcutResolver(), log: _log, settings: settings);
            _autoRetention = new AutoRetentionService(_database, settings, _log);
            _autoBackup = new AutoBackupService(_database, settings, _log);
            _existenceMonitor = new FileExistenceMonitor(_database, _log);
            _viewModel = new MainViewModel(
                _database, _monitor, new AutoStartService(), settings, _log, _autoRetention,
                autoBackup: _autoBackup, existenceMonitor: _existenceMonitor);
            _viewModel.PropertyChanged += OnRecordingPropertyChanged;
            _viewModel.WindowPlacementImported += OnWindowPlacementImported;
            _window = new MainWindow(_viewModel);
            _window.Closing += OnWindowClosing;
            if (!isScreenshotRun)
            {
                WindowPlacementHelper.Apply(_window, _viewModel.GetWindowPlacement());
                _instanceActivation = new SingleInstanceActivation(ActivationEventName,
                    () => Dispatcher.BeginInvoke(new Action(ShowWindow)));
            }

            CreateTrayIcon();
            var settingsScreenshotIndex = screenshotsEnabled
                ? Array.FindIndex(e.Args,
                    arg => arg.Equals("--screenshot-settings", StringComparison.OrdinalIgnoreCase))
                : -1;
            var diagnosticsScreenshotIndex = screenshotsEnabled
                ? Array.FindIndex(e.Args,
                    arg => arg.Equals("--screenshot-diagnostics", StringComparison.OrdinalIgnoreCase))
                : -1;
            var itemDetailsScreenshotIndex = screenshotsEnabled
                ? Array.FindIndex(e.Args,
                    arg => arg.Equals("--screenshot-item-details", StringComparison.OrdinalIgnoreCase))
                : -1;
            var screenshotIndex = screenshotsEnabled
                ? Array.FindIndex(e.Args,
                    arg => arg.Equals("--screenshot", StringComparison.OrdinalIgnoreCase))
                : -1;
            var inactiveSelectionScreenshotIndex = screenshotsEnabled
                ? Array.FindIndex(e.Args,
                    arg => arg.Equals("--screenshot-inactive-selection",
                        StringComparison.OrdinalIgnoreCase))
                : -1;
            var deleteScreenshotIndex = screenshotsEnabled
                ? Array.FindIndex(e.Args,
                    arg => arg.Equals("--screenshot-delete", StringComparison.OrdinalIgnoreCase))
                : -1;
            var isBackground = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);
            if (!isBackground && !isScreenshotRun)
            {
                ShowWindow();
            }

            await _viewModel.InitializeAsync();

            if (!isScreenshotRun)
            {
                _autoBackup.Start();
                _autoRetention?.Start();
                _existenceMonitor.HistoryChanged += OnExistenceChanged;
                _existenceMonitor.Start();
            }

            var projectsScreenshotIndex = isScreenshotRun
                ? Array.FindIndex(e.Args, arg => arg.Equals("--screenshot-projects", StringComparison.OrdinalIgnoreCase))
                : -1;
            if (projectsScreenshotIndex >= 0 && projectsScreenshotIndex + 1 < e.Args.Length)
            {
                var projectsWindow = new ProjectSettingsWindow(_viewModel);
                projectsWindow.Show();
                projectsWindow.UpdateLayout();
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(projectsWindow, e.Args[projectsScreenshotIndex + 1]);
                projectsWindow.Close();
                await ExitApplicationAsync();
            }
            else if (settingsScreenshotIndex >= 0 && settingsScreenshotIndex + 1 < e.Args.Length)
            {
                var settingsWindow = new StorageSettingsWindow(_viewModel);
                settingsWindow.Show();
                if (e.Args.Contains("--scroll-settings-encryption", StringComparer.OrdinalIgnoreCase))
                    settingsWindow.PrepareEncryptionScreenshot();
                else if (e.Args.Contains("--scroll-settings-auto-retention", StringComparer.OrdinalIgnoreCase))
                    settingsWindow.PrepareAutoRetentionScreenshot();
                else if (e.Args.Contains("--scroll-settings-updates", StringComparer.OrdinalIgnoreCase))
                    settingsWindow.PrepareUpdatesScreenshot();
                else if (e.Args.Contains("--scroll-settings-bottom", StringComparer.OrdinalIgnoreCase))
                    settingsWindow.PrepareBottomScreenshot();
                settingsWindow.UpdateLayout();
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(settingsWindow, e.Args[settingsScreenshotIndex + 1]);
                settingsWindow.Close();
                await ExitApplicationAsync();
            }
            else if (diagnosticsScreenshotIndex >= 0 &&
                     diagnosticsScreenshotIndex + 1 < e.Args.Length)
            {
                var diagnosticsWindow = new DiagnosticsWindow(_viewModel);
                diagnosticsWindow.Show();
                await diagnosticsWindow.RefreshReportAsync();
                diagnosticsWindow.UpdateLayout();
                await Dispatcher.InvokeAsync(
                    () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(diagnosticsWindow, e.Args[diagnosticsScreenshotIndex + 1]);
                diagnosticsWindow.Close();
                await ExitApplicationAsync();
            }
            else if (deleteScreenshotIndex >= 0 &&
                     deleteScreenshotIndex + 1 < e.Args.Length)
            {
                var deleteFilterMode = e.Args.Contains("--delete-filter",
                    StringComparer.OrdinalIgnoreCase);
                _viewModel.SelectedItem = _viewModel.Items.FirstOrDefault();
                var filterSummary = string.Join(" · ",
                    _viewModel.FilterChips.Select(chip =>
                        chip.Label.Replace(" ×", string.Empty, StringComparison.Ordinal)));
                if (deleteFilterMode && _viewModel.SelectedItem is { } screenshotItem)
                {
                    filterSummary = LocalizationManager.Instance.Format(
                        "검색: {0}", "Search: {0}", screenshotItem.DisplayName);
                }

                var deleteWindow = new HistoryDeleteWindow(
                    deleteFilterMode ? null : _viewModel.SelectedItem,
                    deleteFilterMode || _viewModel.HasActiveHistoryFilter,
                    deleteFilterMode ? 1 : 0,
                    filterSummary,
                    LocalizationManager.Instance.Translate(
                        "기간 조건에 걸린 항목도 그 항목의 전체 열기 이력과 함께 삭제됩니다."));
                deleteWindow.Show();
                deleteWindow.UpdateLayout();
                await Dispatcher.InvokeAsync(
                    () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(deleteWindow, e.Args[deleteScreenshotIndex + 1]);
                deleteWindow.Close();
                await ExitApplicationAsync();
            }
            else if (itemDetailsScreenshotIndex >= 0 &&
                     itemDetailsScreenshotIndex + 1 < e.Args.Length)
            {
                _viewModel.SelectedItem = _viewModel.Items.FirstOrDefault();
                var detailsWindow = new ItemDetailsWindow(
                    LocalizationManager.Instance.Translate("항목 상세"),
                    await _viewModel.BuildSelectedItemDetailsReportAsync());
                detailsWindow.Show();
                detailsWindow.UpdateLayout();
                await Dispatcher.InvokeAsync(
                    () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(detailsWindow, e.Args[itemDetailsScreenshotIndex + 1]);
                detailsWindow.Close();
                await ExitApplicationAsync();
            }
            else if (inactiveSelectionScreenshotIndex >= 0 &&
                     inactiveSelectionScreenshotIndex + 1 < e.Args.Length)
            {
                _window.Show();
                _window.PrepareInactiveSelectionScreenshot();
                _window.UpdateLayout();
                await Dispatcher.InvokeAsync(
                    () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(_window, e.Args[inactiveSelectionScreenshotIndex + 1]);
                await ExitApplicationAsync();
            }
            else if (screenshotIndex >= 0 && screenshotIndex + 1 < e.Args.Length)
            {
                _window.Show();
                _window.UpdateLayout();
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(_window, e.Args[screenshotIndex + 1]);
                await ExitApplicationAsync();
            }
        }
        catch (Exception ex)
        {
            _log.Error("Application startup failed.", ex);
            System.Windows.MessageBox.Show(LocalizationManager.Instance.Translate(
                    $"FindHistory를 시작하지 못했습니다.\n\n{ex.Message}"), "FindHistory",
                MessageBoxButton.OK, MessageBoxImage.Error);
            await ExitApplicationAsync();
        }
    }

    private void OnExistenceChanged(object? sender, EventArgs e) => _viewModel?.NotifyExistenceChanged();

    private void RegisterUnhandledExceptionLogging()
    {
        // Command failures are handled at their boundary. Other unhandled UI failures remain fatal:
        // continuing with unknown database or UI state could damage history. Log before shutdown.
        DispatcherUnhandledException += (_, args) =>
            _log.Error("Unhandled UI exception.", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                _log.Error("Unhandled application exception.", exception);
            }
            else
            {
                _log.Warning($"Unhandled non-exception object: {args.ExceptionObject}");
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _log.Error("Unobserved background task exception.", args.Exception);
            args.SetObserved();
        };
    }

    private static void SaveScreenshot(Window window, string outputPath)
    {
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static bool HasOutputArgument(IReadOnlyList<string> arguments, string option)
    {
        for (var index = 0; index < arguments.Count - 1; index++)
        {
            if (arguments[index].Equals(option, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(arguments[index + 1]))
            {
                return true;
            }
        }
        return false;
    }

    private void CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        _trayOpenItem = new Forms.ToolStripMenuItem();
        _trayOpenItem.Click += (_, _) => ShowWindow();
        menu.Items.Add(_trayOpenItem);
        _trayRefreshItem = new Forms.ToolStripMenuItem();
        _trayRefreshItem.Click += (_, _) =>
        {
            if (_viewModel?.RefreshCommand.CanExecute(null) == true)
            {
                _viewModel.RefreshCommand.Execute(null);
            }
        };
        menu.Items.Add(_trayRefreshItem);
        _trayPauseItem = new Forms.ToolStripMenuItem();
        _trayPauseItem.Click += (_, _) =>
        {
            if (_viewModel?.ToggleRecordingCommand.CanExecute(null) == true)
            {
                _viewModel.ToggleRecordingCommand.Execute(null);
            }
        };
        menu.Items.Add(_trayPauseItem);
        _trayDataStorageItem = new Forms.ToolStripMenuItem();
        _trayDataStorageItem.Click += (_, _) => ShowDataStorageWindow();
        menu.Items.Add(_trayDataStorageItem);
        _trayDiagnosticsItem = new Forms.ToolStripMenuItem();
        _trayDiagnosticsItem.Click += (_, _) => ShowDiagnosticsWindow();
        menu.Items.Add(_trayDiagnosticsItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        _trayExitItem = new Forms.ToolStripMenuItem();
        _trayExitItem.Click += (_, _) => _ = ExitApplicationAsync();
        menu.Items.Add(_trayExitItem);
        LocalizationManager.Instance.PropertyChanged += OnLanguageChanged;
        UpdateTrayLanguage();

        _trayApplicationIcon = LoadTrayIcon();
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "FindHistory - " + LocalizationManager.Instance.Translate(
                _monitor?.IsRecordingPaused == true ? "기록 일시정지 중" : "최근 항목 기록 중"),
            Icon = _trayApplicationIcon,
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => ShowWindow();
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ShowWindow();
            }
        };
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalizationManager.Language))
        {
            UpdateTrayLanguage();
        }
    }

    private void OnRecordingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsRecordingPaused)) UpdateTrayLanguage();
    }

    private void UpdateTrayLanguage()
    {
        _trayOpenItem?.Text = LocalizationManager.Instance.Translate("FindHistory 열기");
        _trayRefreshItem?.Text = LocalizationManager.Instance.Translate("새로고침");
        _trayPauseItem?.Text = LocalizationManager.Instance.Translate(
            _viewModel?.IsRecordingPaused == true ? "기록 다시 시작" : "기록 일시정지");
        _trayDataStorageItem?.Text = LocalizationManager.Instance.Translate("데이터 저장소");
        _trayDiagnosticsItem?.Text = LocalizationManager.Instance.Translate("진단");
        _trayExitItem?.Text = LocalizationManager.Instance.Translate("종료");
        if (_trayIcon is not null)
        {
            _trayIcon.Text = "FindHistory - " + LocalizationManager.Instance.Translate(
                _monitor?.IsRecordingPaused == true ? "기록 일시정지 중" : "최근 항목 기록 중");
        }
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var resource = GetResourceStream(new Uri("pack://application:,,,/Assets/findhistory.ico"));
            if (resource is not null)
            {
                using var icon = new System.Drawing.Icon(resource.Stream);
                return (System.Drawing.Icon)icon.Clone();
            }
        }
        catch (Exception)
        {
            // 아이콘 리소스가 손상되어도 앱 기록 기능은 계속 시작한다.
        }

        return (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
    }

    private void ShowDataStorageWindow()
    {
        if (_window is null || _viewModel is null)
        {
            return;
        }
        ShowWindow();
        new StorageSettingsWindow(_viewModel) { Owner = _window }.ShowDialog();
    }

    private void ShowDiagnosticsWindow()
    {
        if (_window is null || _viewModel is null)
        {
            return;
        }
        ShowWindow();
        new DiagnosticsWindow(_viewModel) { Owner = _window }.ShowDialog();
    }

    private void ShowWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Activate();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        var wasExiting = _isExiting;
        if (!_isExiting)
        {
            if (!_isScreenshotRun)
            {
                SaveWindowPlacement();
            }
            _isExiting = true;
            _log.Information("Windows session ending; window placement saved.");
        }
        base.OnSessionEnding(e);
        if (e.Cancel)
        {
            _isExiting = wasExiting;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        if (!_isExiting && !_isScreenshotRun)
        {
            SaveWindowPlacement();
            _log.Information("Application exiting; window placement saved.");
        }
        base.OnExit(e);
    }

    private void OnWindowPlacementImported(object? sender, EventArgs e)
    {
        if (_window is null || _viewModel?.ImportedWindowPlacement is not { } placement)
        {
            return;
        }
        WindowPlacementHelper.Apply(_window, placement);
    }

    private void OnSystemParametersChanged(object? sender,
        System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isExiting || _isScreenshotRun || _window is null)
        {
            return;
        }
        if (e.PropertyName is not (nameof(SystemParameters.VirtualScreenLeft)
            or nameof(SystemParameters.VirtualScreenTop)
            or nameof(SystemParameters.VirtualScreenWidth)
            or nameof(SystemParameters.VirtualScreenHeight)
            or nameof(SystemParameters.PrimaryScreenWidth)
            or nameof(SystemParameters.PrimaryScreenHeight)))
        {
            return;
        }
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_window is null || _isExiting || _isScreenshotRun)
            {
                return;
            }
            WindowPlacementHelper.ClampToVirtualScreen(_window);
        }));
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        if (!_isScreenshotRun)
        {
            SaveWindowPlacement();
        }
        e.Cancel = true;
        _window?.Hide();
    }

    private void SaveWindowPlacement()
    {
        if (_window is null || _viewModel is null)
        {
            return;
        }
        var placement = WindowPlacementHelper.Capture(_window);
        if (placement is not null)
        {
            _viewModel.SaveWindowPlacement(placement);
        }
    }

    private async Task ExitApplicationAsync()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        if (!_isScreenshotRun)
        {
            SaveWindowPlacement();
        }
        _log.Information("FindHistory shutdown requested.");
        try
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnRecordingPropertyChanged;
                _viewModel.WindowPlacementImported -= OnWindowPlacementImported;
            }
            _viewModel?.Dispose();
            _viewModel = null;
            if (_monitor is not null)
            {
                await _monitor.DisposeAsync();
                _monitor = null;
            }
        }
        catch (Exception ex)
        {
            _log.Error("An error occurred while stopping background services.", ex);
        }
        finally
        {
            _instanceActivation?.Dispose();
            _instanceActivation = null;
            if (_existenceMonitor is not null)
            {
                _existenceMonitor.HistoryChanged -= OnExistenceChanged;
                try { await _existenceMonitor.DisposeAsync(); }
                catch (Exception ex) { _log.Error("Stopping file existence refresh failed.", ex); }
                _existenceMonitor = null;
            }
            if (_autoBackup is not null)
            {
                try { await _autoBackup.DisposeAsync(); }
                catch (Exception ex) { _log.Error("Stopping automatic backup failed.", ex); }
                _autoBackup = null;
            }
            if (_autoRetention is not null)
            {
                try { await _autoRetention.DisposeAsync(); }
                catch (Exception ex) { _log.Error("Stopping automatic retention failed.", ex); }
                _autoRetention = null;
            }
            LocalizationManager.Instance.PropertyChanged -= OnLanguageChanged;
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            _trayApplicationIcon?.Dispose();
            _trayApplicationIcon = null;
            _window?.Close();
            var database = _database;
            _database = null;
            if (database is not null)
            {
                try
                {
                    await database.DisposeAsync();
                }
                catch (Exception ex)
                {
                    _log.Error("An error occurred while closing the database.", ex);
                }
            }
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
            _log.Information("FindHistory shutdown completed.");
            Shutdown();
        }
    }
}
