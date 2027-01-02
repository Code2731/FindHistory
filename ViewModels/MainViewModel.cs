using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.Localization;

namespace FindHistory.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    public const int ResultsPageSize = 500;
    private readonly RecentDatabase _database;
    private readonly RecentItemsMonitor _monitor;
    private readonly AutoStartService _autoStart;
    private readonly AppSettingsService _settings;
    private readonly AppLogService _log;
    private readonly AutoRetentionService? _autoRetention;
    private readonly AutoBackupService? _autoBackup;
    private readonly FileExistenceMonitor? _existenceMonitor;
    private readonly Action<string> _copyToClipboard;
    private readonly UpdateService _updateService;
    private UpdateCheckResult? _updateResult;
    private UpdateState _updateState = UpdateState.NotChecked;
    private string? _updateErrorText;
    private string? _downloadedUpdatePath;
    private int _updateDownloadPercent;
    private CancellationTokenSource? _updateCancellation;
    private bool _isUpdateBusy;
    private CancellationTokenSource? _searchCancellation;
    private CancellationTokenSource? _activityCancellation;
    private long _loadSequence;
    private long _activityLoadSequence;
    private long _storageLoadSequence;
    private DatabaseStorageStatistics? _storageStatistics;
    private bool _storageStatisticsFailed;
    private sealed class UpdateProgressReporter(Action<double> report) : IProgress<double>
    {
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;

        public void Report(double value)
        {
            if (_context is null)
            {
                report(value);
                return;
            }
            _context.Post(_ => report(value), null);
        }
    }

    private string _searchText = string.Empty;
    private DateRangeOption _selectedDateRange;
    private DateTime? _specificDate = DateTime.Today;
    private RecentItem? _selectedItem;
    private string _statusText = "최근 항목을 불러오는 중…";
    private string _summaryText = "기록 준비 중";
    private string _monitorStatusText = "기록 준비 중";
    private bool _isMonitorHealthy;
    private bool _autoStartEnabled;
    private bool _isBusy;
    private bool _initialized;
    private bool _disposed;
    private IReadOnlyList<RecentItem> _items = [];
    private ICollectionView? _resultsView;
    private readonly List<SearchPageCursor?> _pageCursors = [null];
    private int _currentPage = 1;
    private long _totalMatches;
    private bool _hasNextPage;
    private SearchPageCursor? _nextPageCursor;
    private IReadOnlyList<ActivityWeek> _activityWeeks = [];
    private string _activityPeriodText = "최근 활동 준비 중";
    private string _activitySummaryText = string.Empty;
    private double _lastSearchLatencyMilliseconds;
    private string _extensionFilter = string.Empty;
    private string _folderFilter = string.Empty;
    private ExistenceOption _selectedExistence;
    private IReadOnlyList<ExistenceOption> _existenceOptions = BuildExistenceOptions();
    private CollectionSourceOption _selectedSource;
    private IReadOnlyList<CollectionSourceOption> _sourceOptions = BuildSourceOptions();
    private ApplicationFilterOption _selectedApplication = new(string.Empty, string.Empty);
    private IReadOnlyList<ApplicationFilterOption> _applicationOptions = [];
    private bool _applicationOptionsDirty = true;
    private IReadOnlyList<DateRangeOption> _dateRanges = BuildDateRanges();
    private IReadOnlyList<RetentionLimitOption> _autoRetentionDayOptions = [];
    private IReadOnlyList<RetentionLimitOption> _autoRetentionItemOptions = [];
    private IReadOnlyList<SavedSearch> _savedSearches;
    private SavedSearch? _selectedSavedSearch;
    private IReadOnlyList<ThemeOption> _themeOptions = [];

    public IReadOnlyList<LanguageOption> LanguageOptions { get; } =
        [new("ko", "한국어"), new("en", "English")];

    public string SelectedLanguage
    {
        get => _settings.Language;
        set
        {
            if (string.Equals(value, _settings.Language, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                _settings.SetLanguage(value);
                LocalizationManager.Instance.SetLanguage(_settings.Language);
                StatusText = "언어를 변경했습니다.";
            }
            catch (Exception ex)
            {
                _log.Error("Saving the language setting failed.", ex);
                StatusText = $"언어 설정 저장 실패: {ex.Message}";
                OnPropertyChanged();
            }
        }
    }

    public record LanguageOption(string Code, string Label);

    public IReadOnlyList<ThemeOption> ThemeOptions
    {
        get => _themeOptions;
        private set => SetField(ref _themeOptions, value);
    }

    public string SelectedTheme
    {
        get => _settings.Theme;
        set
        {
            if (value is null)
            {
                return;
            }

            var normalized = ThemeManager.Normalize(value);
            if (string.Equals(normalized, _settings.Theme, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            try
            {
                _settings.SetTheme(normalized);
                ThemeManager.Apply(normalized);
                StatusText = LocalizationManager.Instance.Translate("화면 테마를 변경했습니다.");
            }
            catch (Exception ex)
            {
                _log.Error("Saving the theme setting failed.", ex);
                StatusText = LocalizationManager.Instance.Format(
                    "화면 테마 설정 저장 실패: {0}",
                    "Could not save color theme setting: {0}", ex.Message);
                OnPropertyChanged();
            }
        }
    }

    public record ThemeOption(string Code, string Label);

    private static IReadOnlyList<ThemeOption> BuildThemeOptions() =>
    [
        new(ThemeManager.Dark, LocalizationManager.Instance.Translate("다크")),
        new(ThemeManager.Light, LocalizationManager.Instance.Translate("라이트"))
    ];

    public string AppBuildVersion { get; } = typeof(MainViewModel).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)
        ?? "?";

    public string AppVersionText => "v" + AppBuildVersion.Split('+', 2)[0];

    public IReadOnlyList<ExistenceOption> ExistenceOptions
    {
        get => _existenceOptions;
        private set => SetField(ref _existenceOptions, value);
    }

    public string ExtensionFilter
    {
        get => _extensionFilter;
        set
        {
            if (SetField(ref _extensionFilter, value))
            {
                ClearSavedSearchSelection();
                NotifyFilterChipsChanged();
                RaiseHistoryDeletionScopeChanged();
                ScheduleReload(resetPage: true);
            }
        }
    }

    public string FolderFilter
    {
        get => _folderFilter;
        private set
        {
            if (SetField(ref _folderFilter, value))
            {
                ClearSavedSearchSelection();
                NotifyFilterChipsChanged();
                RaiseHistoryDeletionScopeChanged();
                ScheduleReload(resetPage: true);
            }
        }
    }

    public ExistenceOption SelectedExistence
    {
        get => _selectedExistence;
        set
        {
            if (value is not null && SetField(ref _selectedExistence, value))
            {
                ClearSavedSearchSelection();
                NotifyFilterChipsChanged();
                RaiseHistoryDeletionScopeChanged();
                ScheduleReload(resetPage: true);
            }
        }
    }

    public IReadOnlyList<CollectionSourceOption> SourceOptions
    {
        get => _sourceOptions;
        private set => SetField(ref _sourceOptions, value);
    }

    public CollectionSourceOption SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (value is not null && SetField(ref _selectedSource, value))
            {
                ClearSavedSearchSelection();
                NotifyFilterChipsChanged();
                RaiseHistoryDeletionScopeChanged();
                ScheduleReload(resetPage: true);
            }
        }
    }

    public IReadOnlyList<ApplicationFilterOption> ApplicationOptions
    {
        get => _applicationOptions;
        private set => SetField(ref _applicationOptions, value);
    }

    public ApplicationFilterOption SelectedApplication
    {
        get => _selectedApplication;
        set
        {
            if (value is not null && SetField(ref _selectedApplication, value))
            {
                ClearSavedSearchSelection();
                NotifyFilterChipsChanged();
                RaiseHistoryDeletionScopeChanged();
                ScheduleReload(resetPage: true);
            }
        }
    }

    public IReadOnlyList<SavedSearch> SavedSearches
    {
        get => _savedSearches;
        private set => SetField(ref _savedSearches, value);
    }

    public bool HasSelectedSavedSearch => SelectedSavedSearch is not null;

    public SavedSearch? SelectedSavedSearch
    {
        get => _selectedSavedSearch;
        set
        {
            if (value is null)
            {
                if (SetField(ref _selectedSavedSearch, null))
                {
                    RemoveSavedSearchCommand.RaiseCanExecuteChanged();
                    OnPropertyChanged(nameof(HasSelectedSavedSearch));
                }
                return;
            }
            if (value == _selectedSavedSearch) return;
            ApplySearchState(value.SearchText, value.Extension,
                ExistenceOptions.First(option => option.Exists == value.Exists), value.Folder,
                value.IsSpecificDate ? value.SpecificDate ?? DateTime.Today : SpecificDate,
                SavedSearchDateRangeResolver.Resolve(value, DateRanges),
                SourceOptions.FirstOrDefault(option => option.Source == value.CollectionSource) ?? SourceOptions[0],
                ResolveApplicationOption(value.ApplicationName, value.NoApplication),
                value);
        }
    }

    private void ApplySearchState(string? searchText, string? extension, ExistenceOption existence,
        string? folder, DateTime? specificDate, DateRangeOption range, CollectionSourceOption source,
        ApplicationFilterOption application, SavedSearch? preset)
    {
        searchText ??= string.Empty;
        extension ??= string.Empty;
        folder ??= string.Empty;
        specificDate = HistoryDateRangeFactory.NormalizeCalendarDate(specificDate);
        var searchChanged = _searchText != searchText;
        var extensionChanged = _extensionFilter != extension;
        var existenceChanged = _selectedExistence != existence;
        var folderChanged = _folderFilter != folder;
        var sourceChanged = _selectedSource != source;
        var applicationChanged = _selectedApplication != application;
        var dateChanged = _specificDate != specificDate;
        var rangeChanged = _selectedDateRange != range;
        var presetChanged = _selectedSavedSearch != preset;

        // Assign all conditions before notifying bindings. No observer should see a partial preset.
        _searchText = searchText;
        _extensionFilter = extension;
        _selectedExistence = existence;
        _folderFilter = folder;
        _selectedSource = source;
        _selectedApplication = application;
        _specificDate = specificDate;
        _selectedDateRange = range;
        _selectedSavedSearch = preset;

        if (presetChanged)
        {
            OnPropertyChanged(nameof(SelectedSavedSearch));
            OnPropertyChanged(nameof(HasSelectedSavedSearch));
            RemoveSavedSearchCommand.RaiseCanExecuteChanged();
        }
        if (searchChanged)
        {
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(SearchSuggestions));
            ClearSearchCommand.RaiseCanExecuteChanged();
        }
        if (extensionChanged) OnPropertyChanged(nameof(ExtensionFilter));
        if (existenceChanged) OnPropertyChanged(nameof(SelectedExistence));
        if (sourceChanged) OnPropertyChanged(nameof(SelectedSource));
        if (applicationChanged) OnPropertyChanged(nameof(SelectedApplication));
        if (folderChanged) OnPropertyChanged(nameof(FolderFilter));
        if (dateChanged) OnPropertyChanged(nameof(SpecificDate));
        if (rangeChanged)
        {
            OnPropertyChanged(nameof(SelectedDateRange));
            OnPropertyChanged(nameof(IsSpecificDateSelected));
        }
        var filterChipsChanged = extensionChanged || existenceChanged || sourceChanged || applicationChanged ||
                                 folderChanged || rangeChanged || (dateChanged && range.IsSpecificDate);
        if (filterChipsChanged)
            NotifyFilterChipsChanged();
        if (searchChanged || filterChipsChanged)
            RaiseHistoryDeletionScopeChanged();
        if (dateChanged || rangeChanged) UpdateActivitySelection();
        if (searchChanged || extensionChanged || existenceChanged || sourceChanged || applicationChanged ||
            folderChanged || rangeChanged || (dateChanged && range.IsSpecificDate))
            ScheduleReload(resetPage: true);
    }

    public bool HasActiveFilters => FilterChips.Count > 0;
    public bool HasActiveHistoryFilter =>
        !string.IsNullOrWhiteSpace(SearchText) || FilterChips.Count > 0;

    public IReadOnlyList<FilterChip> FilterChips
    {
        get
        {
            var chips = new List<FilterChip>();
            if (!string.IsNullOrWhiteSpace(ExtensionFilter))
                chips.Add(new("extension", LocalizationManager.Instance.Format(
                    "확장자: {0} ×", "Extension: {0} ×", ExtensionFilter.Trim())));
            if (SelectedExistence.Exists is not null)
                chips.Add(new("exists", LocalizationManager.Instance.Format(
                    "상태: {0} ×", "Status: {0} ×", SelectedExistence.Label)));
            if (SelectedSource.Source is not null)
                chips.Add(new("source", LocalizationManager.Instance.Format(
                    "출처: {0} ×", "Source: {0} ×", SelectedSource.Label)));
            if (SelectedApplication.NoApplication ||
                !string.IsNullOrWhiteSpace(SelectedApplication.Value))
                chips.Add(new("application", LocalizationManager.Instance.Format(
                    "앱: {0} ×", "Application: {0} ×", SelectedApplication.Label)));
            if (FolderFilter.Length > 0)
                chips.Add(new("folder", LocalizationManager.Instance.Format(
                    "폴더: {0} ×", "Folder: {0} ×", FolderFilter)));
            if (SelectedDateRange != DateRanges[0])
                chips.Add(new("date", LocalizationManager.Instance.Format(
                    "기간: {0} ×", "Period: {0} ×", BuildSelectedDateRange()?.Label ?? string.Empty)));
            return chips;
        }
    }

    public RelayCommand ChooseFolderCommand { get; }
    public RelayCommand<FilterChip> RemoveFilterCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }
    public RelayCommand SaveSearchCommand { get; }
    public RelayCommand RemoveSavedSearchCommand { get; }
    public AsyncCommand DeleteHistoryCommand { get; }

    private void ChooseFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = LocalizationManager.Instance.Translate(
                "이 폴더와 하위 폴더의 기록을 검색합니다"),
            UseDescriptionForTitle = true,
            SelectedPath = FolderFilter
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) FolderFilter = dialog.SelectedPath;
    }

    private void SaveCurrentSearch()
    {
        var dialog = new SaveSearchDialog(SavedSearches.Select(search => search.Name).ToArray())
            { Owner = System.Windows.Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) return;

        var savedSearch = new SavedSearch(
            Guid.NewGuid(), dialog.SearchName, SearchText, ExtensionFilter, SelectedExistence.Exists,
            FolderFilter, SelectedDateRange.IsSpecificDate ? null : SelectedDateRange.CalendarDayCount,
            SelectedDateRange.IsSpecificDate ? SpecificDate : null, SelectedDateRange.IsSpecificDate,
            SelectedSource.Source, SelectedApplication.Value, SelectedApplication.NoApplication);
        try
        {
            var overwrite = dialog.OverwriteExisting;
            SavedSearch stored;
            if (overwrite)
            {
                var updated = _settings.UpdateSavedSearchByName(savedSearch);
                if (updated is null)
                {
                    if (!_settings.AddSavedSearch(savedSearch))
                    {
                        ShowSavedSearchLimit();
                        return;
                    }
                    overwrite = false;
                    stored = _settings.SavedSearches.Single(search =>
                        string.Equals(search.Name?.Trim(), savedSearch.Name,
                            StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    stored = updated;
                }
            }
            else
            {
                if (!_settings.AddSavedSearch(savedSearch))
                {
                    ShowSavedSearchLimit();
                    return;
                }
                stored = savedSearch;
            }

            SavedSearches = _settings.SavedSearches.ToArray();
            SelectedSavedSearch = stored;
            StatusText = overwrite
                ? $"'{stored.Name}' 저장 검색을 덮어썼습니다."
                : $"'{stored.Name}' 검색을 저장했습니다.";
        }
        catch (Exception ex)
        {
            _log.Error("Saving a search preset failed.", ex);
            StatusText = $"검색 저장 실패: {ex.Message}";
        }
    }

    private void ShowSavedSearchLimit() =>
        StatusText = LocalizationManager.Instance.Format(
            "저장 검색은 최대 {0}개까지 보관할 수 있습니다.",
            "You can save up to {0} searches.", AppSettingsService.MaxSavedSearches);

    private void RemoveSelectedSavedSearch()
    {
        if (SelectedSavedSearch is not { } selected) return;
        try
        {
            _settings.RemoveSavedSearch(selected.Id);
            SavedSearches = _settings.SavedSearches.ToArray();
            SelectedSavedSearch = null;
            StatusText = $"'{selected.Name}' 저장 검색을 삭제했습니다.";
        }
        catch (Exception ex)
        {
            _log.Error("Removing a saved search failed.", ex);
            StatusText = $"저장 검색 삭제 실패: {ex.Message}";
        }
    }

    private void ClearSavedSearchSelection()
    {
        if (SelectedSavedSearch is not null)
        {
            SelectedSavedSearch = null;
        }
    }

    private void RaiseHistoryDeletionScopeChanged()
    {
        OnPropertyChanged(nameof(HasActiveHistoryFilter));
        DeleteHistoryCommand?.RaiseCanExecuteChanged();
    }

    private void RemoveFilter(FilterChip chip)
    {
        switch (chip.Key)
        {
            case "extension": ExtensionFilter = string.Empty; break;
            case "exists": SelectedExistence = ExistenceOptions[0]; break;
            case "source": SelectedSource = SourceOptions[0]; break;
            case "application": SelectedApplication = ApplicationOptions[0]; break;
            case "folder": FolderFilter = string.Empty; break;
            case "date": SelectedDateRange = DateRanges[0]; break;
        }
    }

    public IReadOnlyList<RecentItem> Items
    {
        get => _items;
        private set
        {
            if (SetField(ref _items, value)) RebuildResultsView();
        }
    }

    public ICollectionView ResultsView => _resultsView ??= CreateResultsView();

    public int CurrentPage => _currentPage;
    public long TotalMatches => _totalMatches;
    public long TotalPages => Math.Max(1, (_totalMatches + ResultsPageSize - 1) / ResultsPageSize);
    public bool HasPagination => _totalMatches > ResultsPageSize;
    public bool HasPreviousPage => _currentPage > 1;
    public bool HasNextPage => _hasNextPage;
    public string PageText => LocalizationManager.Instance.Format(
        "{0:N0} / {1:N0} 페이지", "Page {0:N0} of {1:N0}", _currentPage, TotalPages);

    private ICollectionView CreateResultsView()
    {
        if (ProjectGroupingEnabled)
        {
            return ProjectGrouping.CreateView(Items, Projects);
        }
        if (FolderGroupingEnabled)
        {
            return FolderGrouping.CreateView(Items, true);
        }
        return ApplicationGrouping.CreateView(Items, ApplicationGroupingEnabled);
    }

    public IReadOnlyList<ProjectDefinition> Projects => _settings.Projects;

    public bool ProjectGroupingEnabled
    {
        get => _settings.ProjectGroupingEnabled;
        set
        {
            if (value == ProjectGroupingEnabled) return;
            try
            {
                _settings.SetProjectGrouping(value);
                RebuildResultsView();
            }
            catch (Exception ex)
            {
                _log.Error("Saving project grouping failed.", ex);
                StatusText = LocalizationManager.Instance.Format(
                    "프로젝트 보기 저장 실패: {0}", "Saving project view failed: {0}", ex.Message);
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(FolderGroupingEnabled));
            OnPropertyChanged(nameof(ApplicationGroupingEnabled));
        }
    }

    public bool SaveProject(ProjectDefinition project) => ChangeProjects(() => _settings.SaveProject(project));
    public bool RemoveProject(Guid id) => ChangeProjects(() => _settings.RemoveProject(id));

    private bool ChangeProjects(Action save)
    {
        try
        {
            save();
            OnPropertyChanged(nameof(Projects));
            RebuildResultsView();
            StatusText = LocalizationManager.Instance.Translate("프로젝트 설정을 저장했습니다.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Saving projects failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "프로젝트 저장 실패: {0}", "Saving projects failed: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
            return false;
        }
    }

    public bool FolderGroupingEnabled
    {
        get => _settings.FolderGroupingEnabled;
        set
        {
            if (value == _settings.FolderGroupingEnabled) return;
            try
            {
                _settings.SetFolderGrouping(value);
                RebuildResultsView();
            }
            catch (Exception ex)
            {
                _log.Error("Saving folder grouping failed.", ex);
                StatusText = LocalizationManager.Instance.Format(
                    "폴더 그룹화 설정 저장 실패: {0}", "Saving folder grouping failed: {0}", ex.Message);
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProjectGroupingEnabled));
            OnPropertyChanged(nameof(ApplicationGroupingEnabled));
        }
    }

    public bool ApplicationGroupingEnabled
    {
        get => _settings.ApplicationGroupingEnabled;
        set
        {
            if (value == _settings.ApplicationGroupingEnabled) return;
            try
            {
                _settings.SetApplicationGrouping(value);
                RebuildResultsView();
            }
            catch (Exception ex)
            {
                _log.Error("Saving application grouping failed.", ex);
                StatusText = LocalizationManager.Instance.Format(
                    "앱 그룹화 설정 저장 실패: {0}", "Saving application grouping failed: {0}",
                    ex.Message);
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(FolderGroupingEnabled));
            OnPropertyChanged(nameof(ProjectGroupingEnabled));
        }
    }

    private void RebuildResultsView()
    {
        var selectedId = SelectedItem?.Id;
        _resultsView = CreateResultsView();
        OnPropertyChanged(nameof(ResultsView));
        SelectedItem = selectedId is null ? null : Items.FirstOrDefault(item => item.Id == selectedId);
        OnPropertyChanged(nameof(SelectedItem));
    }

    public IReadOnlyList<ActivityWeek> ActivityWeeks
    {
        get => _activityWeeks;
        private set => SetField(ref _activityWeeks, value);
    }

    public string ActivityPeriodText
    {
        get => _activityPeriodText;
        private set => SetField(ref _activityPeriodText, value);
    }

    public string ActivitySummaryText
    {
        get => _activitySummaryText;
        private set => SetField(ref _activitySummaryText, value);
    }

    public IReadOnlyList<DateRangeOption> DateRanges
    {
        get => _dateRanges;
        private set => SetField(ref _dateRanges, value);
    }

    public MainViewModel(
        RecentDatabase database,
        RecentItemsMonitor monitor,
        AutoStartService autoStart,
        AppSettingsService settings,
        AppLogService log,
        AutoRetentionService? autoRetention = null,
        UpdateService? updateService = null,
        Action<string>? copyToClipboard = null,
        AutoBackupService? autoBackup = null,
        FileExistenceMonitor? existenceMonitor = null)
    {
        _database = database;
        _monitor = monitor;
        _autoStart = autoStart;
        _settings = settings;
        _log = log;
        _autoRetention = autoRetention;
        _autoBackup = autoBackup;
        _existenceMonitor = existenceMonitor;
        if (_autoRetention is not null)
        {
            _autoRetention.StatusChanged += OnAutoRetentionStatusChanged;
        }
        if (_autoBackup is not null)
        {
            _autoBackup.StatusChanged += OnAutoBackupStatusChanged;
        }
        _copyToClipboard = copyToClipboard ?? new Action<string>(text => System.Windows.Clipboard.SetText(text));
        _updateService = updateService ?? new UpdateService();
        LocalizationManager.Instance.SetLanguage(_settings.Language);
        DateRanges = BuildDateRanges();
        ThemeOptions = BuildThemeOptions();
        ExistenceOptions = BuildExistenceOptions();
        AutoRetentionDayOptions = BuildAutoRetentionDayOptions(_settings.AutoRetentionDays);
        AutoRetentionItemOptions = BuildAutoRetentionItemOptions(_settings.AutoRetentionMaxItems);
        LocalizationManager.Instance.PropertyChanged += OnLanguageChanged;
        _selectedDateRange = DateRanges[0];
        _selectedExistence = ExistenceOptions[0];
        _selectedSource = SourceOptions[0];
        ApplicationOptions = BuildApplicationOptions([]);
        _selectedApplication = ApplicationOptions[0];
        _savedSearches = _settings.SavedSearches.ToArray();
        ChooseFolderCommand = new RelayCommand(ChooseFolder);
        RemoveFilterCommand = new RelayCommand<FilterChip>(RemoveFilter);
        ClearFiltersCommand = new RelayCommand(() => ApplySearchState(
            SearchText, string.Empty, ExistenceOptions[0], string.Empty, SpecificDate, DateRanges[0],
            SourceOptions[0], ApplicationOptions[0], null), () => HasActiveFilters);
        SaveSearchCommand = new RelayCommand(SaveCurrentSearch);
        RemoveSavedSearchCommand = new RelayCommand(RemoveSelectedSavedSearch,
            () => SelectedSavedSearch is not null);
        _autoStartEnabled = TryGetAutoStart(autoStart);

        RefreshCommand = new AsyncCommand(RefreshAsync, OnCommandError, () => !IsBusy);
        ToggleRecordingCommand = new AsyncCommand(ToggleRecordingAsync, OnCommandError, () => !IsBusy);
        DeleteHistoryCommand = new AsyncCommand(DeleteHistoryAsync, OnCommandError,
            () => !IsBusy && (SelectedItem is not null || HasActiveHistoryFilter));
        CheckExistenceCommand = new AsyncCommand(CheckSelectedExistenceAsync, OnCommandError,
            () => !IsBusy && SelectedItem is not null);
        OpenCommand = new RelayCommand(OpenSelected, () => SelectedItem is not null);
        RevealCommand = new RelayCommand(RevealSelected, () => SelectedItem is not null);
        CopyPathCommand = new RelayCommand(CopySelectedPath, () => SelectedItem is not null);
        CopyNameCommand = new RelayCommand(CopySelectedName, () => SelectedItem is not null);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty, () => SearchText.Length > 0);
        SelectActivityDateCommand = new RelayCommand<ActivityDay>(SelectActivityDate,
            day => day.CanSelect);
        PreviousPageCommand = new AsyncCommand(GoToPreviousPageAsync, OnCommandError,
            () => !IsBusy && HasPreviousPage);
        NextPageCommand = new AsyncCommand(GoToNextPageAsync, OnCommandError,
            () => !IsBusy && HasNextPage);
    }

    private static IReadOnlyList<ExistenceOption> BuildExistenceOptions() =>
    [
        new(LocalizationManager.Instance.Translate("전체 상태"), null),
        new(LocalizationManager.Instance.Translate("존재함 (저장된 상태)"), true),
        new(LocalizationManager.Instance.Translate("찾을 수 없음"), false)
    ];

    private static IReadOnlyList<CollectionSourceOption> BuildSourceOptions() =>
    [
        new(LocalizationManager.Instance.Translate("전체 출처"), null),
        new(CollectionSource.Recent.DisplayName(), CollectionSource.Recent),
        new(CollectionSource.OpenSave.DisplayName(), CollectionSource.OpenSave),
        new(CollectionSource.Editor.DisplayName(), CollectionSource.Editor),
        new(CollectionSource.LastVisited.DisplayName(), CollectionSource.LastVisited),
        new(CollectionSource.RecentDocs.DisplayName(), CollectionSource.RecentDocs),
        new(CollectionSource.JumpList.DisplayName(), CollectionSource.JumpList),
        new(CollectionSource.Uri.DisplayName(), CollectionSource.Uri)
    ];

    private static IReadOnlyList<ApplicationFilterOption> BuildApplicationOptions(
        IEnumerable<string> applicationNames)
    {
        var options = new List<ApplicationFilterOption>
        {
            new(LocalizationManager.Instance.Translate("전체 앱"), string.Empty),
            new(LocalizationManager.Instance.Translate("앱 없음"), string.Empty, NoApplication: true)
        };
        options.AddRange(applicationNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .Select(name => new ApplicationFilterOption(name, name)));
        return options;
    }

    private void UpdateApplicationOptions(IReadOnlyList<string> applicationNames)
    {
        var selectedValue = _selectedApplication.Value;
        var selectedNoApplication = _selectedApplication.NoApplication;
        var options = BuildApplicationOptions(applicationNames).ToList();
        if (!selectedNoApplication && !string.IsNullOrWhiteSpace(selectedValue) &&
            !options.Any(option => string.Equals(option.Value, selectedValue,
                StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new ApplicationFilterOption(selectedValue, selectedValue));
        }

        ApplicationOptions = options;
        _selectedApplication = options.FirstOrDefault(option =>
            option.NoApplication == selectedNoApplication &&
            string.Equals(option.Value, selectedValue, StringComparison.OrdinalIgnoreCase)) ?? options[0];
        OnPropertyChanged(nameof(SelectedApplication));
        NotifyFilterChipsChanged();
    }

    private ApplicationFilterOption ResolveApplicationOption(string? applicationName, bool noApplication)
    {
        if (noApplication)
        {
            return ApplicationOptions.FirstOrDefault(option => option.NoApplication) ??
                   ApplicationOptions[0];
        }

        var value = applicationName?.Trim() ?? string.Empty;
        var option = ApplicationOptions.FirstOrDefault(item =>
            string.Equals(item.Value, value, StringComparison.OrdinalIgnoreCase));
        if (option is not null || value.Length == 0)
        {
            return option ?? ApplicationOptions[0];
        }

        option = new ApplicationFilterOption(value, value);
        ApplicationOptions = [.. ApplicationOptions, option];
        return option;
    }

    private static IReadOnlyList<RetentionLimitOption> BuildAutoRetentionDayOptions(int selectedValue)
    {
        var options = new List<RetentionLimitOption>
        {
            new(0, LocalizationManager.Instance.Translate("제한 없음"))
        };
        foreach (var days in new[] { 7, 30, 90, 180, 365, 730 })
        {
            options.Add(new(days, LocalizationManager.Instance.Format(
                "{0}일", "{0} days", days)));
        }
        if (selectedValue > 0 && options.All(option => option.Value != selectedValue))
        {
            options.Add(new(selectedValue, LocalizationManager.Instance.Format(
                "{0}일", "{0} days", selectedValue)));
        }
        return options;
    }

    private static IReadOnlyList<RetentionLimitOption> BuildAutoRetentionItemOptions(int selectedValue)
    {
        var options = new List<RetentionLimitOption>
        {
            new(0, LocalizationManager.Instance.Translate("제한 없음"))
        };
        foreach (var items in new[] { 1_000, 5_000, 10_000, 50_000, 100_000, 500_000, 1_000_000 })
        {
            options.Add(new(items, LocalizationManager.Instance.Format(
                "{0:N0}개", "{0:N0} items", items)));
        }
        if (selectedValue > 0 && options.All(option => option.Value != selectedValue))
        {
            options.Add(new(selectedValue, LocalizationManager.Instance.Format(
                "{0:N0}개", "{0:N0} items", selectedValue)));
        }
        return options;
    }

    private static IReadOnlyList<DateRangeOption> BuildDateRanges() =>
    [
        new(LocalizationManager.Instance.Translate("전체 기간")),
        new(LocalizationManager.Instance.Translate("오늘"), 1),
        new(LocalizationManager.Instance.Translate("최근 7일"), 7),
        new(LocalizationManager.Instance.Translate("최근 30일"), 30),
        new(LocalizationManager.Instance.Translate("최근 1년"), 365),
        new(LocalizationManager.Instance.Translate("날짜 지정"), IsSpecificDate: true)
    ];

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LocalizationManager.Language)) return;

        var selectedDays = SelectedDateRange.CalendarDayCount;
        var selectedSpecificDate = SelectedDateRange.IsSpecificDate;
        var selectedExists = SelectedExistence.Exists;
        var selectedSource = SelectedSource.Source;
        DateRanges = BuildDateRanges();
        ThemeOptions = BuildThemeOptions();
        ExistenceOptions = BuildExistenceOptions();
        SourceOptions = BuildSourceOptions();
        AutoRetentionDayOptions = BuildAutoRetentionDayOptions(_settings.AutoRetentionDays);
        AutoRetentionItemOptions = BuildAutoRetentionItemOptions(_settings.AutoRetentionMaxItems);
        UpdateApplicationOptions(ApplicationOptions
            .Where(option => !string.IsNullOrWhiteSpace(option.Value))
            .Select(option => option.Value)
            .ToArray());
        _selectedDateRange = DateRanges.First(option =>
            option.CalendarDayCount == selectedDays && option.IsSpecificDate == selectedSpecificDate);
        _selectedExistence = ExistenceOptions.First(option => option.Exists == selectedExists);
        _selectedSource = SourceOptions.First(option => option.Source == selectedSource);
        OnPropertyChanged(nameof(SelectedDateRange));
        OnPropertyChanged(nameof(SelectedExistence));
        OnPropertyChanged(nameof(SelectedSource));
        OnPropertyChanged(nameof(IsSpecificDateSelected));
        NotifyFilterChipsChanged();
        Items = Items.ToArray();
        ActivityWeeks = ActivityWeeks.ToArray();
        OnPropertyChanged(nameof(ActivityPeriodText));
        OnPropertyChanged(nameof(ActivitySummaryText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(MonitorStatusText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SelectedLanguage));
        OnPropertyChanged(nameof(RecordingToggleText));
        OnPropertyChanged(nameof(StorageStatisticsText));
        OnPropertyChanged(nameof(DatabaseEncryptionStatusText));
        OnPropertyChanged(nameof(AutoBackupStatusText));
        OnPropertyChanged(nameof(AutoRetentionStatusText));
        OnPropertyChanged(nameof(RecoveredSettingsNoticeText));
        OnPropertyChanged(nameof(UpdateCurrentVersionText));
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(UpdateReleaseMetadataText));
        OnPropertyChanged(nameof(HasUpdateReleaseMetadata));
        OnPropertyChanged(nameof(PageText));
        if (_initialized)
        {
            ScheduleReload();
            ScheduleActivityReload();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand ToggleRecordingCommand { get; }
    public AsyncCommand PreviousPageCommand { get; }
    public AsyncCommand NextPageCommand { get; }
    public AsyncCommand CheckExistenceCommand { get; }

    private void OnCommandError(Exception exception)
    {
        _log.Error("An asynchronous UI command failed.", exception);
        StatusText = LocalizationManager.Instance.Format(
            "작업 실패: {0}", "Operation failed: {0}", exception.Message);
    }
    public RelayCommand OpenCommand { get; }
    public RelayCommand RevealCommand { get; }
    public RelayCommand CopyPathCommand { get; }
    public RelayCommand CopyNameCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand<ActivityDay> SelectActivityDateCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value))
            {
                ClearSearchCommand.RaiseCanExecuteChanged();
                ClearSavedSearchSelection();
                RaiseHistoryDeletionScopeChanged();
                OnPropertyChanged(nameof(SearchSuggestions));
                ScheduleReload(resetPage: true);
            }
        }
    }

    public IReadOnlyList<string> SearchSuggestions
    {
        get
        {
            var recent = _settings.RecentSearches;
            if (recent.Count == 0)
            {
                return [];
            }
            var query = _searchText.Trim();
            if (query.Length == 0)
            {
                return recent;
            }
            return recent
                .Where(item => !string.Equals(item, query, StringComparison.OrdinalIgnoreCase) &&
                               item.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(AppSettingsService.MaxRecentSearches)
                .ToArray();
        }
    }

    public bool CommitCurrentSearch() => RememberSearch(SearchText);

    public void ApplySearchSuggestion(string suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion))
        {
            return;
        }
        SearchText = suggestion;
        RememberSearch(suggestion);
    }

    public bool RemoveRecentSearch(string? query)
    {
        try
        {
            if (!_settings.RemoveRecentSearch(query))
            {
                return false;
            }
            OnPropertyChanged(nameof(SearchSuggestions));
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"Removing a recent search failed: {ex.GetType().Name}.");
            StatusText = LocalizationManager.Instance.Format(
                "최근 검색어 삭제 실패: {0}", "Could not remove recent search: {0}", ex.Message);
            return false;
        }
    }

    private bool RememberSearch(string? query)
    {
        try
        {
            if (!_settings.AddRecentSearch(query))
            {
                return false;
            }
            OnPropertyChanged(nameof(SearchSuggestions));
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"Saving a recent search failed: {ex.GetType().Name}.");
            StatusText = LocalizationManager.Instance.Format(
                "최근 검색어 저장 실패: {0}", "Could not save recent search: {0}", ex.Message);
            return false;
        }
    }

    public bool ClearRecentSearches()
    {
        try
        {
            if (!_settings.ClearRecentSearches())
            {
                return false;
            }
            OnPropertyChanged(nameof(SearchSuggestions));
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"Clearing recent searches failed: {ex.GetType().Name}.");
            StatusText = LocalizationManager.Instance.Format(
                "최근 검색어 지우기 실패: {0}", "Could not clear recent searches: {0}", ex.Message);
            return false;
        }
    }

    public DateRangeOption SelectedDateRange
    {
        get => _selectedDateRange;
        set
        {
            if (value is not null && SetField(ref _selectedDateRange, value))
            {
                OnPropertyChanged(nameof(IsSpecificDateSelected));
                NotifyFilterChipsChanged();
                ClearSavedSearchSelection();
                UpdateActivitySelection();
                ScheduleReload(resetPage: true);
            }
        }
    }

    public bool IsSpecificDateSelected => SelectedDateRange.IsSpecificDate;

    public DateTime? SpecificDate
    {
        get => _specificDate;
        set
        {
            var normalizedDate = HistoryDateRangeFactory.NormalizeCalendarDate(value);
            if (SetField(ref _specificDate, normalizedDate))
            {
                ClearSavedSearchSelection();
                NotifyFilterChipsChanged();
                UpdateActivitySelection();
                if (IsSpecificDateSelected)
                {
                    ScheduleReload(resetPage: true);
                }
            }
        }
    }

    public bool HasSelectedItem => SelectedItem is not null;

    public RecentItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetField(ref _selectedItem, value))
            {
                OpenCommand.RaiseCanExecuteChanged();
                RevealCommand.RaiseCanExecuteChanged();
                CopyPathCommand.RaiseCanExecuteChanged();
                CopyNameCommand.RaiseCanExecuteChanged();
                CheckExistenceCommand.RaiseCanExecuteChanged();
                DeleteHistoryCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(HasSelectedItem));
            }
        }
    }

    public string StatusText
    {
        get => LocalizationManager.Instance.Translate(_statusText);
        private set => SetField(ref _statusText, value);
    }

    public string SummaryText
    {
        get => LocalizationManager.Instance.Translate(_summaryText);
        private set => SetField(ref _summaryText, value);
    }

    public string MonitorStatusText
    {
        get => LocalizationManager.Instance.Translate(_monitorStatusText);
        private set => SetField(ref _monitorStatusText, value);
    }

    public bool IsMonitorHealthy
    {
        get => _isMonitorHealthy;
        private set => SetField(ref _isMonitorHealthy, value);
    }

    public double LastSearchLatencyMilliseconds
    {
        get => _lastSearchLatencyMilliseconds;
        private set => SetField(ref _lastSearchLatencyMilliseconds, value);
    }

    public string DatabasePath => _database.DatabasePath;

    public string DatabaseDirectory => Path.GetDirectoryName(DatabasePath) ?? DatabasePath;

    public bool IsDatabaseEncrypted => _database.IsEncrypted;

    public string DatabaseEncryptionStatusText => LocalizationManager.Instance.Translate(
        IsDatabaseEncrypted ? "암호화됨 (SQLCipher · DPAPI 키)" : "암호화되지 않음");
    public bool RecoveredFromCorruptSettings => _settings.RecoveredFromCorruptSettings;
    public bool HasRecoveredSettingsBackup =>
        _settings.RecoveredSettingsBackupPath is { } path && File.Exists(path);
    public string RecoveredSettingsNoticeText => !RecoveredFromCorruptSettings
        ? string.Empty
        : LocalizationManager.Instance.Translate(HasRecoveredSettingsBackup
            ? "손상된 설정 파일을 백업하고 기본 설정으로 시작했습니다."
            : "손상된 설정 파일을 백업하지 못하고 기본 설정으로 시작했습니다.");

    public bool IsUpdateBusy => _isUpdateBusy;
    public bool IsUpdateCheckEnabled => !_isUpdateBusy;
    public bool IsUpdateAvailable => _updateResult?.IsUpdateAvailable == true;
    public bool IsUpdateDownloadEnabled => IsUpdateAvailable && !_isUpdateBusy;
    public bool CanDownloadUpdate => IsUpdateAvailable &&
        _updateState is UpdateState.Available or UpdateState.DownloadFailed or UpdateState.Cancelled;
    public bool IsUpdateReady => _updateState == UpdateState.Ready;
    public bool IsUpdateDownloading => _updateState == UpdateState.Downloading;
    public int UpdateDownloadPercent => _updateDownloadPercent;
    public WindowPlacement? GetWindowPlacement() => _settings.GetWindowPlacement();

    public void SaveWindowPlacement(WindowPlacement placement)
    {
        try
        {
            _settings.SetWindowPlacement(placement);
        }
        catch (Exception ex)
        {
            _log.Warning($"Saving window placement failed: {ex.GetType().Name}.");
        }
    }

    public bool ExportSettings(string destinationPath)
    {
        try
        {
            _settings.ExportSettings(destinationPath);
            _log.Information("Settings exported.");
            StatusText = LocalizationManager.Instance.Format(
                "설정을 내보냈습니다: {0}", "Settings exported: {0}", destinationPath);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"Settings export failed: {ex.GetType().Name}.");
            StatusText = LocalizationManager.Instance.Format(
                "설정 내보내기 실패: {0}", "Settings export failed: {0}", ex.Message);
            return false;
        }
    }

    public async Task<bool> ImportSettingsAsync(string sourcePath)
    {
        try
        {
            _settings.ImportSettings(sourcePath);
            LocalizationManager.Instance.SetLanguage(_settings.Language);
            ThemeManager.Apply(_settings.Theme);
            SavedSearches = _settings.SavedSearches.ToArray();
            SelectedSavedSearch = null;
            AutoRetentionDayOptions = BuildAutoRetentionDayOptions(_settings.AutoRetentionDays);
            AutoRetentionItemOptions = BuildAutoRetentionItemOptions(_settings.AutoRetentionMaxItems);
            _applicationOptionsDirty = true;
            await _monitor.RefreshConfigurationAsync();
            UpdateMonitorStatus();
            RebuildResultsView();
            OnPropertyChanged(nameof(SelectedLanguage));
            OnPropertyChanged(nameof(SelectedTheme));
            OnPropertyChanged(nameof(Projects));
            OnPropertyChanged(nameof(ProjectGroupingEnabled));
            OnPropertyChanged(nameof(FolderGroupingEnabled));
            OnPropertyChanged(nameof(ApplicationGroupingEnabled));
            OnPropertyChanged(nameof(AutoBackupEnabled));
            OnPropertyChanged(nameof(AutoBackupRetention));
            OnPropertyChanged(nameof(AutoBackupStatusText));
            OnPropertyChanged(nameof(AutoRetentionEnabled));
            OnPropertyChanged(nameof(AutoRetentionDays));
            OnPropertyChanged(nameof(AutoRetentionMaxItems));
            OnPropertyChanged(nameof(AutoRetentionStatusText));
            OnPropertyChanged(nameof(IsRecordingPaused));
            OnPropertyChanged(nameof(RecordingToggleText));
            OnPropertyChanged(nameof(ExcludedFolders));
            OnPropertyChanged(nameof(SearchSuggestions));
            OnPropertyChanged(nameof(UpdateCurrentVersionText));
            _log.Information("Settings imported and applied.");
            StatusText = LocalizationManager.Instance.Translate("설정을 가져와 적용했습니다.");
            var importedPlacement = _settings.GetWindowPlacement();
            if (importedPlacement is not null)
            {
                ImportedWindowPlacement = importedPlacement;
                WindowPlacementImported?.Invoke(this, EventArgs.Empty);
            }
            if (_autoBackup is not null && _settings.AutoBackupEnabled)
            {
                _ = CheckAutoBackupAfterSettingChangeAsync();
            }
            if (_autoRetention is not null && _settings.AutoRetentionEnabled)
            {
                TriggerAutoRetentionCheck();
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"Settings import failed: {ex.GetType().Name}.");
            StatusText = LocalizationManager.Instance.Format(
                "설정 가져오기 실패: {0}", "Settings import failed: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
            return false;
        }
    }

    public string? DownloadedUpdatePath => _downloadedUpdatePath;
    public WindowPlacement? ImportedWindowPlacement { get; private set; }
    public event EventHandler? WindowPlacementImported;
    public string UpdateReleaseNotes =>
        _updateResult is { IsUpdateAvailable: true } update
            ? update.ReleaseNotes ?? string.Empty
            : string.Empty;
    public bool HasUpdateReleaseNotes => UpdateReleaseNotes.Length > 0;
    public string? AvailableUpdateVersion =>
        _updateResult?.IsUpdateAvailable == true ? _updateResult.LatestVersion : null;
    public string? UpdateReleasePageUrl =>
        _updateResult?.IsUpdateAvailable == true ? _updateResult.ReleasePageUrl : null;
    public string UpdateCurrentVersionText => LocalizationManager.Instance.Format(
        "현재 버전: {0}", "Current version: {0}", AppVersionText);
    public bool HasUpdateReleaseMetadata => UpdateReleaseMetadataText.Length > 0;
    public string UpdateReleaseMetadataText
    {
        get
        {
            if (_updateResult is not { IsUpdateAvailable: true } update)
            {
                return string.Empty;
            }
            var parts = new List<string>();
            if (update.PublishedAt is { } publishedAt)
            {
                parts.Add(LocalizationManager.Instance.Format(
                    "릴리스 날짜: {0}", "Released: {0}",
                    publishedAt.ToLocalTime().ToString("yyyy-MM-dd")));
            }
            if (update.InstallerSize > 0)
            {
                parts.Add(LocalizationManager.Instance.Format(
                    "설치 프로그램 크기: {0}", "Installer size: {0}",
                    FormatBytes(update.InstallerSize)));
            }
            return string.Join(" · ", parts);
        }
    }

    public string UpdateStatusText => _updateState switch
    {
        UpdateState.NotChecked => LocalizationManager.Instance.Translate("업데이트를 확인하지 않았습니다."),
        UpdateState.Checking => LocalizationManager.Instance.Translate("업데이트를 확인하는 중…"),
        UpdateState.UpToDate => LocalizationManager.Instance.Format(
            "최신 버전을 사용 중입니다: {0}", "You are using the latest version: {0}",
            "v" + (_updateResult?.LatestVersion ?? _updateService.CurrentVersion)),
        UpdateState.Available => LocalizationManager.Instance.Format(
            "새 버전 v{0}을(를) 사용할 수 있습니다.", "A new version is available: v{0}.",
            _updateResult?.LatestVersion ?? string.Empty),
        UpdateState.Downloading => FormatUpdateDownloadingStatus(),
        UpdateState.Ready => LocalizationManager.Instance.Translate(
            "업데이트 설치 프로그램이 준비되었습니다. 트레이에서 FindHistory를 종료한 뒤 실행하세요."),
        UpdateState.Cancelled => LocalizationManager.Instance.Translate(
            "업데이트 다운로드가 취소되었습니다."),
        UpdateState.CheckFailed => LocalizationManager.Instance.Format(
            "업데이트 확인 실패: {0}", "Update check failed: {0}",
            LocalizationManager.Instance.Translate(_updateErrorText ?? string.Empty)),
        UpdateState.DownloadFailed => LocalizationManager.Instance.Format(
            "업데이트 다운로드 실패: {0}", "Update download failed: {0}",
            LocalizationManager.Instance.Translate(_updateErrorText ?? string.Empty)),
        _ => string.Empty
    };

    private string FormatUpdateDownloadingStatus()
    {
        var version = _updateResult?.LatestVersion ?? string.Empty;
        return _updateDownloadPercent > 0
            ? LocalizationManager.Instance.Format(
                "v{0} 다운로드 및 검증 중… {1}%",
                "Downloading and verifying v{0}… {1}%", version, _updateDownloadPercent)
            : LocalizationManager.Instance.Format(
                "v{0} 다운로드 및 검증 중…", "Downloading and verifying v{0}…", version);
    }

    private void ReportUpdateDownloadProgress(double value)
    {
        if (_disposed)
        {
            return;
        }
        var percent = (int)Math.Clamp(
            Math.Round(value * 100, MidpointRounding.AwayFromZero), 0, 100);
        if (percent == _updateDownloadPercent)
        {
            return;
        }
        _updateDownloadPercent = percent;
        OnPropertyChanged(nameof(UpdateDownloadPercent));
        OnPropertyChanged(nameof(UpdateStatusText));
    }

    private enum UpdateState
    {
        NotChecked,
        Checking,
        UpToDate,
        Available,
        Downloading,
        Ready,
        Cancelled,
        CheckFailed,
        DownloadFailed
    }

    private void NotifyUpdateStateChanged()
    {
        OnPropertyChanged(nameof(IsUpdateBusy));
        OnPropertyChanged(nameof(IsUpdateCheckEnabled));
        OnPropertyChanged(nameof(IsUpdateAvailable));
        OnPropertyChanged(nameof(IsUpdateDownloadEnabled));
        OnPropertyChanged(nameof(CanDownloadUpdate));
        OnPropertyChanged(nameof(IsUpdateReady));
        OnPropertyChanged(nameof(IsUpdateDownloading));
        OnPropertyChanged(nameof(UpdateDownloadPercent));
        OnPropertyChanged(nameof(DownloadedUpdatePath));
        OnPropertyChanged(nameof(UpdateReleaseNotes));
        OnPropertyChanged(nameof(HasUpdateReleaseNotes));
        OnPropertyChanged(nameof(AvailableUpdateVersion));
        OnPropertyChanged(nameof(UpdateReleasePageUrl));
        OnPropertyChanged(nameof(UpdateReleaseMetadataText));
        OnPropertyChanged(nameof(HasUpdateReleaseMetadata));
        OnPropertyChanged(nameof(UpdateStatusText));
    }

    public async Task<bool> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (_isUpdateBusy)
        {
            return false;
        }
        _isUpdateBusy = true;
        _updateState = UpdateState.Checking;
        _updateErrorText = null;
        NotifyUpdateStateChanged();
        try
        {
            var result = await _updateService.CheckForUpdateAsync(cancellationToken);
            _updateResult = result;
            _updateState = result.IsUpdateAvailable ? UpdateState.Available : UpdateState.UpToDate;
            _log.Information(
                $"Update check completed: current={result.CurrentVersion}, " +
                $"latest={result.LatestVersion}, available={result.IsUpdateAvailable}.");
            return true;
        }
        catch (Exception ex)
        {
            _updateResult = null;
            _updateErrorText = ex.Message;
            _updateState = UpdateState.CheckFailed;
            _log.Warning($"Update check failed: {ex.GetType().Name}.");
            return false;
        }
        finally
        {
            _isUpdateBusy = false;
            NotifyUpdateStateChanged();
        }
    }

    public void CancelUpdateDownload()
    {
        try
        {
            _updateCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The download already finished or was disposed.
        }
    }

    public async Task<bool> DownloadUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (_isUpdateBusy || _updateResult is not { IsUpdateAvailable: true } update)
        {
            return false;
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _updateCancellation = cancellation;
        _isUpdateBusy = true;
        _updateState = UpdateState.Downloading;
        _updateErrorText = null;
        _updateDownloadPercent = 0;
        NotifyUpdateStateChanged();
        try
        {
            var downloaded = await _updateService.DownloadAndVerifyAsync(
                update, new UpdateProgressReporter(ReportUpdateDownloadProgress),
                cancellation.Token);
            _downloadedUpdatePath = downloaded.InstallerPath;
            _updateState = UpdateState.Ready;
            _log.Information(
                $"Update downloaded and verified: version={downloaded.Version}, signature={downloaded.SignatureState}.");
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _updateState = UpdateState.Cancelled;
            _updateErrorText = null;
            _log.Information("Update download cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            _updateErrorText = ex.Message;
            _updateState = UpdateState.DownloadFailed;
            _log.Warning($"Update download failed: {ex.GetType().Name}.");
            return false;
        }
        finally
        {
            if (ReferenceEquals(_updateCancellation, cancellation))
            {
                _updateCancellation = null;
            }
            _isUpdateBusy = false;
            NotifyUpdateStateChanged();
        }
    }

    public async Task<bool> EnableDatabaseEncryptionAsync()
    {
        if (_database.IsEncrypted)
        {
            StatusText = LocalizationManager.Instance.Translate("DB가 이미 암호화되어 있습니다.");
            return false;
        }

        IsBusy = true;
        StatusText = LocalizationManager.Instance.Translate("DB를 암호화하는 중…");
        try
        {
            await _database.EnableEncryptionAsync();
            await RefreshStorageStatisticsAsync();
            StatusText = LocalizationManager.Instance.Translate(
                "DB 암호화를 켰습니다. 같은 폴더의 findhistory.db.key 파일도 함께 보관하세요.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Enabling database encryption failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "DB 암호화 실패: {0}", "Database encryption failed: {0}", ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(IsDatabaseEncrypted));
            OnPropertyChanged(nameof(DatabaseEncryptionStatusText));
            OnPropertyChanged(nameof(DatabaseSizeText));
        }
    }

    public async Task<bool> DisableDatabaseEncryptionAsync()
    {
        if (!_database.IsEncrypted)
        {
            StatusText = LocalizationManager.Instance.Translate("DB가 암호화되어 있지 않습니다.");
            return false;
        }

        IsBusy = true;
        StatusText = LocalizationManager.Instance.Translate("DB 암호화를 해제하는 중…");
        try
        {
            await _database.DisableEncryptionAsync();
            await RefreshStorageStatisticsAsync();
            StatusText = LocalizationManager.Instance.Translate("DB 암호화를 해제했습니다.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Disabling database encryption failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "DB 암호화 해제 실패: {0}", "Disabling database encryption failed: {0}", ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(IsDatabaseEncrypted));
            OnPropertyChanged(nameof(DatabaseEncryptionStatusText));
            OnPropertyChanged(nameof(DatabaseSizeText));
        }
    }

    public async Task<string> CheckDatabaseIntegrityAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var report = await _database.CheckIntegrityAsync(cancellationToken);
            _log.Information(
                $"Database integrity check completed: databaseOk={report.QuickCheckPassed}, " +
                $"searchIndexOk={report.SearchIndexPassed}, encrypted={report.IsEncrypted}.");
            var databaseText = report.QuickCheckPassed
                ? LocalizationManager.Instance.Translate("통과")
                : LocalizationManager.Instance.Format("실패: {0}", "Failed: {0}", report.QuickCheckMessage);
            var indexText = report.SearchIndexPassed
                ? LocalizationManager.Instance.Translate("정상")
                : LocalizationManager.Instance.Format("오류: {0}", "Error: {0}",
                    report.SearchIndexError ?? string.Empty);
            var encryptionText = report.IsEncrypted
                ? LocalizationManager.Instance.Translate(
                    report.KeyFilePresent ? "암호화됨 · 키 파일 있음" : "암호화됨 · 키 파일 없음")
                : LocalizationManager.Instance.Translate("암호화되지 않음");
            var result = LocalizationManager.Instance.Format(
                "DB 무결성: {0} · 검색 인덱스: {1} · 암호화: {2} · 스키마 v{3}",
                "Database integrity: {0} · Search index: {1} · Encryption: {2} · Schema v{3}",
                databaseText, indexText, encryptionText, report.SchemaVersion);
            StatusText = result;
            return result;
        }
        catch (Exception ex)
        {
            _log.Error("Database integrity check failed.", ex);
            var result = LocalizationManager.Instance.Format(
                "DB 무결성 검사 실패: {0}", "Database integrity check failed: {0}", ex.Message);
            StatusText = result;
            return result;
        }
    }

    public async Task<string> RebuildSearchIndexAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            IsBusy = true;
            StatusText = LocalizationManager.Instance.Translate("검색 인덱스를 재구축하는 중…");
            var itemCount = await _database.RebuildSearchIndexAsync(cancellationToken);
            _log.Information($"Search index rebuild completed: {itemCount} items.");
            var result = LocalizationManager.Instance.Format(
                "검색 인덱스 재구축 완료 · 항목 {0:N0}개",
                "Search index rebuilt · {0:N0} items", itemCount);
            StatusText = result;
            return result;
        }
        catch (Exception ex)
        {
            _log.Error("Search index rebuild failed.", ex);
            var result = LocalizationManager.Instance.Format(
                "검색 인덱스 재구축 실패: {0}", "Search index rebuild failed: {0}", ex.Message);
            StatusText = result;
            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public bool IsRecordingPaused => _monitor.IsRecordingPaused;
    public string RecordingToggleText => LocalizationManager.Instance.Translate(
        IsRecordingPaused ? "기록 다시 시작" : "기록 일시정지");
    public IReadOnlyList<string> ExcludedFolders => _settings.ExcludedFolders;

    private async Task ToggleRecordingAsync()
    {
        IsBusy = true;
        try
        {
            _settings.SetRecordingPaused(!IsRecordingPaused);
            await _monitor.RefreshConfigurationAsync();
            StatusText = LocalizationManager.Instance.Translate(IsRecordingPaused
                ? "기록을 일시정지했습니다. 재시작 후에도 유지됩니다."
                : "기록을 다시 시작했습니다. 지금부터 열린 항목을 수집합니다.");
        }
        catch (Exception ex)
        {
            _log.Error("Changing recording pause failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "기록 설정 변경 실패: {0}", "Changing recording settings failed: {0}", ex.Message);
        }
        finally
        {
            UpdateMonitorStatus();
            OnPropertyChanged(nameof(IsRecordingPaused));
            OnPropertyChanged(nameof(RecordingToggleText));
            IsBusy = false;
        }
    }

    public Task<bool> AddExcludedFolderAsync(string path)
    {
        string normalized;
        try
        {
            normalized = ExcludedFolderPathRules.Normalize([path])[0];
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or
                                       NotSupportedException or PathTooLongException)
        {
            return SaveExcludedFoldersAsync(_settings.ExcludedFolders.Append(path));
        }
        if (ExcludedFolderPathRules.IsExcluded(normalized, _settings.ExcludedFolders))
        {
            StatusText = LocalizationManager.Instance.Translate("이미 제외된 폴더입니다.");
            return Task.FromResult(false);
        }
        return SaveExcludedFoldersAsync(_settings.ExcludedFolders.Append(normalized));
    }

    public Task<bool> RemoveExcludedFolderAsync(string path) =>
        SaveExcludedFoldersAsync(_settings.ExcludedFolders.Where(folder =>
            !string.Equals(folder, path, StringComparison.OrdinalIgnoreCase)));

    private async Task<bool> SaveExcludedFoldersAsync(IEnumerable<string> folders)
    {
        IsBusy = true;
        try
        {
            _settings.SetExcludedFolders(folders);
            await _monitor.RefreshConfigurationAsync();
            StatusText = LocalizationManager.Instance.Translate("제외 폴더 설정을 저장했습니다.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Saving excluded folders failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "제외 폴더 설정 저장 실패: {0}", "Saving excluded folders failed: {0}", ex.Message);
            return false;
        }
        finally
        {
            OnPropertyChanged(nameof(ExcludedFolders));
            IsBusy = false;
        }
    }

    public string StorageStatisticsText
    {
        get
        {
            if (_storageStatistics is not { } stats)
                return LocalizationManager.Instance.Translate(_storageStatisticsFailed
                    ? "저장 공간을 확인하지 못했습니다. 다시 계산해 주세요."
                    : "저장 공간을 확인하려면 다시 계산을 누르세요.");
            return LocalizationManager.Instance.Format(
                "전체 파일: {0:N2} MB\nDB: {1:N2} MB · WAL: {2:N2} MB · SHM: {3:N2} MB\nDB 내부 할당: {4:N2} MB · 회수 가능한 빈 페이지: {5:N2} MB",
                "Total files: {0:N2} MB\nDB: {1:N2} MB · WAL: {2:N2} MB · SHM: {3:N2} MB\nAllocated in DB: {4:N2} MB · Reclaimable free pages: {5:N2} MB",
                stats.TotalFileBytes / 1048576d, stats.DatabaseBytes / 1048576d,
                stats.WalBytes / 1048576d, stats.SharedMemoryBytes / 1048576d,
                stats.AllocatedBytes / 1048576d, stats.FreeBytes / 1048576d);
        }
    }

    public async Task RefreshStorageStatisticsAsync()
    {
        var sequence = Interlocked.Increment(ref _storageLoadSequence);
        try
        {
            var stats = await _database.GetStorageStatisticsAsync();
            if (_disposed || sequence != Interlocked.Read(ref _storageLoadSequence) ||
                !string.Equals(stats.DatabasePath, DatabasePath, StringComparison.OrdinalIgnoreCase)) return;
            _storageStatistics = stats;
            _storageStatisticsFailed = false;
        }
        catch (Exception ex)
        {
            _log.Error("Reading database storage statistics failed.", ex);
            if (_disposed || sequence != Interlocked.Read(ref _storageLoadSequence)) return;
            _storageStatistics = null;
            _storageStatisticsFailed = true;
        }
        OnPropertyChanged(nameof(StorageStatisticsText));
        OnPropertyChanged(nameof(DatabaseSizeText));
    }

    public async Task<bool> CompactDatabaseAsync(string expectedDatabasePath)
    {
        IsBusy = true;
        StatusText = LocalizationManager.Instance.Format(
            "기록을 유지하며 DB 공간을 정리하는 중…", "Compacting database without deleting history…");
        try
        {
            await _database.CompactAsync(expectedDatabasePath);
            await RefreshStorageStatisticsAsync();
            StatusText = LocalizationManager.Instance.Format(
                "DB 공간 정리를 완료했습니다. 기록은 유지되었습니다.",
                "Database compaction completed. History was preserved.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Database compaction failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "DB 공간 정리 실패: {0}", "Database compaction failed: {0}", ex.Message);
            return false;
        }
        finally { IsBusy = false; }
    }

    public string DatabaseSizeText
    {
        get
        {
            try
            {
                var bytes = new FileInfo(DatabasePath).Length;
                return bytes >= 1024 * 1024
                    ? $"{bytes / 1024d / 1024d:N1} MB"
                    : $"{Math.Max(1, bytes / 1024d):N0} KB";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return LocalizationManager.Instance.Translate("크기 확인 불가");
            }
        }
    }

    public bool AutoStartEnabled
    {
        get => _autoStartEnabled;
        set
        {
            if (_autoStartEnabled == value)
            {
                return;
            }

            try
            {
                _autoStart.SetEnabled(value);
                SetField(ref _autoStartEnabled, value);
                StatusText = value
                    ? "Windows 시작 시 백그라운드 실행이 켜졌습니다."
                    : "Windows 시작 시 실행이 꺼졌습니다.";
            }
            catch (Exception ex)
            {
                _log.Error("Windows startup registration update failed.", ex);
                StatusText = $"시작 프로그램 설정 실패: {ex.Message}";
                OnPropertyChanged();
            }
        }
    }

    public string AutoBackupDirectory => AppPaths.AutoBackupDirectory;
    public IReadOnlyList<int> AutoBackupRetentionOptions { get; } = Enumerable.Range(1, 30).ToArray();
    public string AutoBackupStatusText => FormatAutoBackupStatus(_autoBackup?.GetStatus());

    private static string FormatAutoBackupStatus(AutoBackupStatus? status)
    {
        if (status is null)
        {
            return string.Empty;
        }
        if (!status.Enabled)
        {
            return LocalizationManager.Instance.Translate("자동 백업이 꺼져 있습니다.");
        }
        if (status.LastCheckSucceeded == false)
        {
            var failureTime = status.LastCheckUtc is { } checkedAt
                ? checkedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : LocalizationManager.Instance.Translate("없음");
            var failureType = status.LastFailureType ?? LocalizationManager.Instance.Translate("알 수 없음");
            return status.LastBackupUtc is { } lastBackupOnFailure
                ? LocalizationManager.Instance.Format(
                    "마지막 확인 실패: {0} ({1}) · 최근 자동 백업: {2} · 관리 백업 {3}개",
                    "Last check failed: {0} ({1}) · Latest automatic backup: {2} · Managed backups: {3}",
                    failureTime, failureType,
                    lastBackupOnFailure.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    status.BackupCount)
                : LocalizationManager.Instance.Format(
                    "마지막 확인 실패: {0} ({1})",
                    "Last check failed: {0} ({1})", failureTime, failureType);
        }
        if (status.LastBackupUtc is { } lastBackup)
        {
            return LocalizationManager.Instance.Format(
                "최근 자동 백업: {0} · 관리 백업 {1}개",
                "Latest automatic backup: {0} · Managed backups: {1}",
                lastBackup.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), status.BackupCount);
        }
        return LocalizationManager.Instance.Translate(status.LastCheckSucceeded == true
            ? "자동 백업을 확인했지만 관리 백업이 없습니다."
            : "아직 자동 백업을 확인하지 않았습니다.");
    }

    public bool AutoBackupEnabled
    {
        get => _settings.AutoBackupEnabled;
        set => SaveAutoBackupSettings(value, AutoBackupRetention);
    }

    public int AutoBackupRetention
    {
        get => _settings.AutoBackupRetention;
        set => SaveAutoBackupSettings(AutoBackupEnabled, value);
    }

    private void SaveAutoBackupSettings(bool enabled, int retention)
    {
        var saved = false;
        try
        {
            _settings.SetAutoBackup(enabled, retention);
            saved = true;
            StatusText = LocalizationManager.Instance.Format(
                "자동 백업 설정을 저장했습니다.", "Automatic backup settings saved.");
        }
        catch (Exception ex)
        {
            _log.Error("Saving automatic backup settings failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "자동 백업 설정 저장 실패: {0}", "Saving automatic backup settings failed: {0}", ex.Message);
            System.Windows.MessageBox.Show(StatusText, LocalizationManager.Instance.Translate("설정"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        OnPropertyChanged(nameof(AutoBackupEnabled));
        OnPropertyChanged(nameof(AutoBackupRetention));
        OnPropertyChanged(nameof(AutoBackupStatusText));
        if (saved && enabled)
        {
            _ = CheckAutoBackupAfterSettingChangeAsync();
        }
    }

    private async Task CheckAutoBackupAfterSettingChangeAsync()
    {
        var service = _autoBackup;
        if (service is null || _disposed)
        {
            return;
        }
        try
        {
            await service.CheckAsync();
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            // Shutdown may dispose the service while an immediate check is still queued.
        }
        catch (Exception ex)
        {
            _log.Error("Automatic backup check after a settings change failed.", ex);
        }
    }

    private void TriggerAutomationAfterDatabaseChange()
    {
        if (_autoBackup is not null && _settings.AutoBackupEnabled)
        {
            _ = CheckAutoBackupAfterSettingChangeAsync();
        }
        if (_autoRetention is not null && _settings.AutoRetentionEnabled)
        {
            TriggerAutoRetentionCheck();
        }
    }

    private void OnAutoBackupStatusChanged(object? sender, EventArgs e) =>
        PostToUi(() => OnPropertyChanged(nameof(AutoBackupStatusText)),
            "automatic backup status update");

    public IReadOnlyList<RetentionLimitOption> AutoRetentionDayOptions
    {
        get => _autoRetentionDayOptions;
        private set => SetField(ref _autoRetentionDayOptions, value);
    }

    public IReadOnlyList<RetentionLimitOption> AutoRetentionItemOptions
    {
        get => _autoRetentionItemOptions;
        private set => SetField(ref _autoRetentionItemOptions, value);
    }

    public string AutoRetentionStatusText =>
        FormatAutoRetentionStatus(_autoRetention?.GetStatus());

    private static string FormatAutoRetentionStatus(AutoRetentionStatus? status)
    {
        if (status is null)
        {
            return string.Empty;
        }
        if (!status.Enabled)
        {
            return LocalizationManager.Instance.Translate("자동 보존이 꺼져 있습니다.");
        }
        if (status.LastCheckSucceeded == false)
        {
            var failureTime = status.LastCheckUtc is { } checkedAt
                ? checkedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : LocalizationManager.Instance.Translate("없음");
            var failureType = status.LastFailureType ??
                              LocalizationManager.Instance.Translate("알 수 없음");
            return LocalizationManager.Instance.Format(
                "마지막 확인 실패: {0} ({1})",
                "Last check failed: {0} ({1})", failureTime, failureType);
        }
        if (status.LastCheckSucceeded is null)
        {
            return LocalizationManager.Instance.Translate("아직 자동 보존을 확인하지 않았습니다.");
        }
        var cleanupTime = status.LastCheckUtc is { } lastCheck
            ? lastCheck.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : LocalizationManager.Instance.Translate("없음");
        if (status.LastDeletedItems > 0 || status.LastDeletedEvents > 0)
        {
            return LocalizationManager.Instance.Format(
                "마지막 정리: {0} · 항목 {1:N0}개 · 이벤트 {2:N0}개 삭제",
                "Last cleanup: {0} · {1:N0} items and {2:N0} events removed",
                cleanupTime, status.LastDeletedItems, status.LastDeletedEvents);
        }
        return LocalizationManager.Instance.Format(
            "마지막 정리: {0} · 삭제된 기록 없음",
            "Last cleanup: {0} · No history removed", cleanupTime);
    }

    private void OnAutoRetentionStatusChanged(object? sender, EventArgs e) =>
        PostToUi(() => OnPropertyChanged(nameof(AutoRetentionStatusText)),
            "automatic retention status update");

    public bool AutoRetentionEnabled
    {
        get => _settings.AutoRetentionEnabled;
        set => SaveAutoRetentionSettings(value, AutoRetentionDays, AutoRetentionMaxItems);
    }

    public int AutoRetentionDays
    {
        get => _settings.AutoRetentionDays;
        set => SaveAutoRetentionSettings(AutoRetentionEnabled, value, AutoRetentionMaxItems);
    }

    public int AutoRetentionMaxItems
    {
        get => _settings.AutoRetentionMaxItems;
        set => SaveAutoRetentionSettings(AutoRetentionEnabled, AutoRetentionDays, value);
    }

    private void SaveAutoRetentionSettings(bool enabled, int days, int maxItems)
    {
        try
        {
            if (enabled && days == 0 && maxItems == 0)
            {
                if (!AutoRetentionEnabled)
                {
                    days = AppSettingsService.DefaultAutoRetentionDays;
                }
                else
                {
                    StatusText = LocalizationManager.Instance.Translate(
                        "자동 보존을 사용하려면 보존 기간 또는 최대 항목 수 중 하나를 선택해야 합니다.");
                    System.Windows.MessageBox.Show(StatusText,
                        LocalizationManager.Instance.Translate("자동 보존"),
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    NotifyAutoRetentionProperties();
                    return;
                }
            }

            _settings.SetAutoRetention(enabled, days, maxItems);
            StatusText = LocalizationManager.Instance.Translate("자동 보존 설정을 저장했습니다.");
            if (enabled)
            {
                TriggerAutoRetentionCheck();
            }
        }
        catch (Exception ex)
        {
            _log.Error("Saving automatic retention settings failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "자동 보존 설정 저장 실패: {0}",
                "Saving automatic retention settings failed: {0}", ex.Message);
            System.Windows.MessageBox.Show(StatusText, LocalizationManager.Instance.Translate("설정"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        NotifyAutoRetentionProperties();
    }

    private void NotifyAutoRetentionProperties()
    {
        if (AutoRetentionDayOptions.All(option => option.Value != _settings.AutoRetentionDays))
        {
            AutoRetentionDayOptions = BuildAutoRetentionDayOptions(_settings.AutoRetentionDays);
        }
        if (AutoRetentionItemOptions.All(option => option.Value != _settings.AutoRetentionMaxItems))
        {
            AutoRetentionItemOptions = BuildAutoRetentionItemOptions(_settings.AutoRetentionMaxItems);
        }
        OnPropertyChanged(nameof(AutoRetentionEnabled));
        OnPropertyChanged(nameof(AutoRetentionDays));
        OnPropertyChanged(nameof(AutoRetentionMaxItems));
        OnPropertyChanged(nameof(AutoRetentionStatusText));
    }

    private void TriggerAutoRetentionCheck()
    {
        if (_autoRetention is null || _disposed)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _autoRetention.CheckAsync();
            }
            catch (Exception ex)
            {
                _log.Error("Automatic retention check after settings change failed.", ex);
            }
        });
    }

    public async Task<bool> ApplyAutoRetentionAsync()
    {
        if (_autoRetention is null)
        {
            StatusText = LocalizationManager.Instance.Translate("자동 보존 정책이 꺼져 있습니다.");
            return false;
        }

        IsBusy = true;
        StatusText = LocalizationManager.Instance.Translate(
            "자동 보존 기준으로 오래된 기록을 정리하는 중…");
        try
        {
            var result = await _autoRetention.CheckAsync();
            if (result is null)
            {
                StatusText = LocalizationManager.Instance.Translate("자동 보존 정책이 꺼져 있습니다.");
                return false;
            }
            if (result.DeletedItems == 0)
            {
                StatusText = LocalizationManager.Instance.Translate("정리할 오래된 기록이 없습니다.");
                return true;
            }

            StatusText = LocalizationManager.Instance.Format(
                "자동 보존 정책으로 기록 {0:N0}개와 열기 이력 {1:N0}개를 정리했습니다.",
                "Automatic retention removed {0:N0} history items and {1:N0} open events.",
                result.DeletedItems, result.DeletedEvents);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Applying automatic retention failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "자동 보존 정리 실패: {0}", "Automatic retention failed: {0}", ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                ToggleRecordingCommand.RaiseCanExecuteChanged();
                DeleteHistoryCommand.RaiseCanExecuteChanged();
                CheckExistenceCommand.RaiseCanExecuteChanged();
                PreviousPageCommand?.RaiseCanExecuteChanged();
                NextPageCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;

        _monitor.HistoryChanged += OnHistoryChanged;
        _monitor.MonitorError += OnMonitorError;
        _monitor.DiagnosticsChanged += OnDiagnosticsChanged;
        if (_autoRetention is not null)
        {
            _autoRetention.HistoryPruned += OnHistoryPruned;
        }
        IsBusy = true;
        try
        {
            await _monitor.StartAsync();
            UpdateMonitorStatus();
            await LoadAsync(CancellationToken.None);
            await LoadActivityAsync(CancellationToken.None);
            StatusText = _settings.RecoveredFromCorruptSettings
                ? "손상된 설정 파일을 백업하고 기본 설정으로 시작했습니다."
                : IsRecordingPaused
                    ? "기록을 일시정지했습니다. 재시작 후에도 유지됩니다."
                    : "최근 항목 폴더를 실시간으로 감시하고 있습니다.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> MoveDatabaseAsync(string destinationDirectory)
    {
        IsBusy = true;
        StatusText = "데이터베이스를 새 위치로 이동하는 중…";
        try
        {
            var destinationPath = Path.Combine(destinationDirectory, "findhistory.db");
            var previousDatabaseRemoved = await _database.MoveToAsync(destinationPath, _settings.SetDatabasePath);
            NotifyDatabaseLocationChanged();
            TriggerAutomationAfterDatabaseChange();
            try
            {
                ResetSearchPage();
                await LoadAsync(CancellationToken.None);
                await LoadActivityAsync(CancellationToken.None);
            }
            catch (Exception refreshException)
            {
                _log.Error("Database moved, but the UI refresh failed.", refreshException);
                StatusText = LocalizationManager.Instance.Format(
                    "DB를 새 위치로 옮겼지만 화면 갱신에 실패했습니다: {0}",
                    "The database moved, but the view could not refresh: {0}",
                    LocalizationManager.Instance.Translate(refreshException.Message));
                return true;
            }

            StatusText = previousDatabaseRemoved
                ? "데이터베이스와 기존 기록을 새 위치로 이동했습니다."
                : "데이터베이스 이동은 완료했지만 이전 위치의 파일을 정리하지 못했습니다. 이전 DB 사본은 보존되어 있습니다.";
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Database move failed.", ex);
            var actualPath = _database.DatabasePath;
            var settingsRestored = TryRestoreSettingsPath(actualPath);
            NotifyDatabaseLocationChanged();
            var recoveryDetails = new List<string>();
            if (!settingsRestored)
            {
                recoveryDetails.Add(LocalizationManager.Instance.Translate("DB 경로 설정 저장 실패"));
            }
            var recoverySuffix = recoveryDetails.Count == 0
                ? string.Empty
                : LocalizationManager.Instance.Format(
                    " ({0}). 현재 DB 경로: {1}", " ({0}). Current database path: {1}",
                    string.Join("; ", recoveryDetails), actualPath);
            StatusText = LocalizationManager.Instance.Format(
                "데이터베이스 이동 실패: {0}{1}", "Database move failed: {0}{1}",
                LocalizationManager.Instance.Translate(ex.Message), recoverySuffix);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> BackupDatabaseAsync(string destinationPath)
    {
        IsBusy = true;
        StatusText = "데이터베이스를 백업하는 중…";
        try
        {
            await _database.BackupToAsync(destinationPath);
            StatusText = $"백업을 저장했습니다: {destinationPath}";
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Database backup failed.", ex);
            StatusText = $"백업에 실패했습니다: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<string?> RestoreDatabaseAsync(string backupPath)
    {
        IsBusy = true;
        StatusText = "백업을 확인하고 복원하는 중…";
        try
        {
            var safetyPath = await _database.RestoreFromAsync(backupPath);
            await ReloadDeletionTombstonesAfterDatabaseChangeAsync();
            ResetSearchPage();
            await LoadAsync(CancellationToken.None);
            await LoadActivityAsync(CancellationToken.None);
            await RefreshStorageStatisticsAsync();
            OnPropertyChanged(nameof(DatabaseSizeText));
            StatusText = $"백업을 복원했습니다. 복원 전 DB 사본: {safetyPath}";
            return safetyPath;
        }
        catch (Exception ex)
        {
            _log.Error("Database restore failed.", ex);
            StatusText = $"복원에 실패했습니다: {ex.Message}";
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ExportDatabaseAsync(string destinationPath, string format)
    {
        IsBusy = true;
        StatusText = $"전체 기록을 {format.ToUpperInvariant()} 파일로 내보내는 중…";
        try
        {
            await _database.ExportToAsync(destinationPath, format);
            StatusText = $"전체 기록을 내보냈습니다: {destinationPath}";
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"Database {format} export failed.", ex);
            StatusText = $"내보내기에 실패했습니다: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ExportCurrentResultsAsync(string destinationPath, string format)
    {
        var searchText = SearchText;
        var dateRange = BuildSelectedDateRange();
        var filters = BuildCurrentFilters();
        IsBusy = true;
        StatusText = "현재 검색 결과를 내보내는 중…";
        try
        {
            await _database.ExportSearchToAsync(destinationPath, format, searchText, dateRange, filters);
            StatusText = LocalizationManager.Instance.Format(
                "현재 검색 조건의 전체 기록을 내보냈습니다: {0}",
                "Exported all history matching current filters to: {0}", destinationPath);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"Search result {format} export failed.", ex);
            StatusText = $"검색 결과 내보내기 실패: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DeleteHistoryAsync()
    {
        var selectedItem = SelectedItem;
        var hasFilter = HasActiveHistoryFilter;
        if (selectedItem is null && !hasFilter)
        {
            return;
        }

        var searchText = SearchText;
        var dateRange = BuildSelectedDateRange();
        var filters = BuildCurrentFilters();
        var filteredItemCount = hasFilter
            ? await _database.CountHistoryDeletionCandidatesAsync(searchText, dateRange, filters)
            : 0;
        var dialog = new HistoryDeleteWindow(
            selectedItem,
            hasFilter,
            filteredItemCount,
            BuildHistoryDeletionSummary(),
            dateRange is null
                ? null
                : LocalizationManager.Instance.Translate(
                    "기간 조건에 걸린 항목도 그 항목의 전체 열기 이력과 함께 삭제됩니다."))
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsBusy = true;
        StatusText = "선택한 기록을 삭제하는 중…";
        try
        {
            var result = dialog.Scope == HistoryDeleteScope.SelectedItem && selectedItem is not null
                ? await _database.DeleteHistoryItemsByIdsAsync([selectedItem.Id])
                : await _database.DeleteHistoryItemsAsync(searchText, dateRange, filters);
            if (result.DeletedItems == 0)
            {
                StatusText = "삭제할 기록이 없습니다.";
                return;
            }

            await _monitor.ReloadDeletionTombstonesAsync();
            _applicationOptionsDirty = true;
            ResetSearchPage();
            await LoadAsync(CancellationToken.None);
            await LoadActivityAsync(CancellationToken.None);
            await RefreshStorageStatisticsAsync();
            StatusText = LocalizationManager.Instance.Format(
                "기록 {0:N0}개와 열기 이력 {1:N0}개를 삭제했습니다.",
                "Deleted {0:N0} history items and {1:N0} open events.",
                result.DeletedItems, result.DeletedEvents);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string BuildHistoryDeletionSummary()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            parts.Add(LocalizationManager.Instance.Format(
                "검색: {0}", "Search: {0}", SearchText.Trim()));
        }

        parts.AddRange(FilterChips.Select(chip =>
            chip.Label.Replace(" ×", string.Empty, StringComparison.Ordinal)));
        return string.Join(" · ", parts);
    }

    private async Task ReloadDeletionTombstonesAfterDatabaseChangeAsync()
    {
        try
        {
            await _monitor.ReloadDeletionTombstonesAsync();
        }
        catch (Exception ex)
        {
            _log.Error("Reloading history deletion tombstones failed.", ex);
        }
    }

    private static bool TryGetAutoStart(AutoStartService autoStart)
    {
        try
        {
            return autoStart.IsEnabled;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool TryRestoreSettingsPath(string path)
    {
        try
        {
            _settings.SetDatabasePath(path);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<bool> UseDatabaseAsync(string databasePath)
    {
        IsBusy = true;
        StatusText = "선택한 데이터베이스를 확인하는 중…";
        var previousPath = _database.DatabasePath;
        try
        {
            await _database.UseAsync(databasePath);
            _settings.SetDatabasePath(_database.DatabasePath);
            NotifyDatabaseLocationChanged();
            TriggerAutomationAfterDatabaseChange();
            await ReloadDeletionTombstonesAfterDatabaseChangeAsync();
            ResetSearchPage();
            await LoadAsync(CancellationToken.None);
            await LoadActivityAsync(CancellationToken.None);
            StatusText = "선택한 데이터베이스를 사용합니다.";
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Database switch failed.", ex);
            string? rollbackError = null;
            if (!string.Equals(_database.DatabasePath, previousPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await _database.UseAsync(previousPath);
                }
                catch (Exception rollbackException)
                {
                    rollbackError = rollbackException.Message;
                    _log.Error("Database switch rollback failed.", rollbackException);
                }
            }

            var actualPath = _database.DatabasePath;
            var settingsRestored = TryRestoreSettingsPath(actualPath);
            NotifyDatabaseLocationChanged();
            await ReloadDeletionTombstonesAfterDatabaseChangeAsync();
            var recoveryDetails = new List<string>();
            if (rollbackError is not null)
            {
                recoveryDetails.Add(LocalizationManager.Instance.Format(
                    "DB 원복 실패: {0}", "Database rollback failed: {0}", rollbackError));
            }
            if (!settingsRestored)
            {
                recoveryDetails.Add(LocalizationManager.Instance.Translate("DB 경로 설정 저장 실패"));
            }
            var recoverySuffix = recoveryDetails.Count == 0
                ? string.Empty
                : LocalizationManager.Instance.Format(
                    " ({0}). 현재 DB 경로: {1}", " ({0}). Current database path: {1}",
                    string.Join("; ", recoveryDetails), actualPath);
            StatusText = LocalizationManager.Instance.Format(
                "데이터베이스를 열 수 없습니다: {0}{1}", "Could not open database: {0}{1}",
                LocalizationManager.Instance.Translate(ex.Message), recoverySuffix);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void CopyDatabasePath()
    {
        try
        {
            _copyToClipboard(DatabasePath);
            StatusText = LocalizationManager.Instance.Translate(
                "데이터베이스 경로를 클립보드에 복사했습니다.");
        }
        catch (Exception ex)
        {
            _log.Error("Copying the database path failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "데이터베이스 경로를 복사하지 못했습니다: {0}",
                "Could not copy the database path: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
        }
    }

    public void OpenSettingsFolder()
    {
        try
        {
            Directory.CreateDirectory(_settings.SettingsDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_settings.SettingsDirectory}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _log.Error("Opening the settings folder failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "설정 폴더를 열 수 없습니다: {0}",
                "Could not open the settings folder: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
        }
    }

    public void OpenDatabaseFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{DatabasePath}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _log.Error("Opening the database folder failed.", ex);
            StatusText = $"데이터 폴더를 열 수 없습니다: {ex.Message}";
        }
    }

    public void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(_log.LogDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_log.LogDirectory}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _log.Error("Opening the log folder failed.", ex);
            StatusText = $"로그 폴더를 열 수 없습니다: {ex.Message}";
        }
    }

    public void RevealRecoveredSettingsBackup()
    {
        var backupPath = _settings.RecoveredSettingsBackupPath;
        if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
        {
            StatusText = LocalizationManager.Instance.Translate(
                "보존된 설정 백업 파일을 찾을 수 없습니다.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{backupPath}\"")
            {
                UseShellExecute = true
            });
            StatusText = LocalizationManager.Instance.Translate(
                "보존된 설정 백업 파일 위치를 열었습니다.");
        }
        catch (Exception ex)
        {
            _log.Error("Opening the recovered settings backup location failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "설정 백업 위치를 열 수 없습니다: {0}",
                "Could not open the settings backup location: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
        }
    }

    public async Task<string> BuildSelectedItemDetailsReportAsync(
        CancellationToken cancellationToken = default)
    {
        if (SelectedItem is not { } item)
        {
            return LocalizationManager.Instance.Translate("선택한 항목이 없습니다.");
        }

        var details = await _database.GetItemSourceDetailsAsync(item.Id, cancellationToken);
        var isEnglish = LocalizationManager.Instance.Language == "en";
        var isWeb = WebUriRules.IsWebAddress(item.TargetPath);
        string Label(string korean) => LocalizationManager.Instance.Translate(korean);
        var builder = new StringBuilder();
        builder.AppendLine(isEnglish ? "FindHistory item details" : "FindHistory 항목 상세")
            .AppendLine($"{Label(isWeb ? "웹 주소" : "파일")}: {item.DisplayName}")
            .AppendLine($"{Label("경로")}: {item.TargetPath}")
            .AppendLine($"{Label("종류")}: {item.ItemKindText}")
            .AppendLine($"{Label("확장자")}: {item.Extension}")
            .AppendLine($"{Label("상태")}: {(isWeb ? Label("접속 확인 안 함") : item.Exists ? Label("존재함") : Label("찾을 수 없음"))}")
            .AppendLine($"{Label("횟수")}: {item.OpenCount:N0}")
            .AppendLine($"{Label("출처")}: {item.SourceSummaryText}");
        if (!string.IsNullOrWhiteSpace(item.ApplicationName))
        {
            builder.AppendLine($"{Label("앱")}: {item.ApplicationName}");
        }

        builder.AppendLine()
            .AppendLine(isEnglish ? "[Collection sources]" : "[수집원]");
        if (details.Count == 0)
        {
            builder.AppendLine(Label("수집원 상세 정보가 없습니다."));
        }
        else
        {
            foreach (var detail in details)
            {
                builder.AppendLine($"{Label("출처")}: {detail.SourceText}")
                    .AppendLine(LocalizationManager.Instance.Format(
                        "  열기: {0:N0}회 (정확 {1:N0}, 추정 {2:N0})",
                        "  Opens: {0:N0} ({1:N0} exact, {2:N0} estimated)",
                        detail.OpenCount, detail.ExactOpenCount, detail.EstimatedOpenCount))
                    .AppendLine($"  {Label("최초 관측")}: {detail.FirstSeen.ToLocalTime():yyyy-MM-dd HH:mm}")
                    .AppendLine($"  {Label("최종 관측")}: {detail.LastSeen.ToLocalTime():yyyy-MM-dd HH:mm}");
                if (!string.IsNullOrWhiteSpace(detail.ApplicationName))
                {
                    builder.AppendLine($"  {Label("앱")}: {detail.ApplicationText}");
                }
                builder.AppendLine($"  {Label("링크 경로")}: {detail.SourceLinkPath}");
            }
        }

        return builder.ToString().TrimEnd();
    }

    public async Task<string> BuildDiagnosticsReportAsync(
        bool maskSensitivePaths = false,
        CancellationToken cancellationToken = default)
    {
        var monitor = _monitor.GetDiagnosticsSnapshot();
        var database = await _database.GetDiagnosticsAsync(cancellationToken);
        var sources = await _database.GetSourceDiagnosticsAsync(cancellationToken);
        var applications = await _database.GetApplicationDiagnosticsAsync(
            cancellationToken: cancellationToken);
        var databaseBytes = TryGetFileSize(DatabasePath);
        var isEnglish = LocalizationManager.Instance.Language == "en";
        string Label(string korean) => LocalizationManager.Instance.Translate(korean);
        var builder = new StringBuilder();
        builder.AppendLine(isEnglish ? "FindHistory Diagnostics" : "FindHistory 진단 정보")
            .AppendLine($"{Label("생성 시각")}: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}")
            .AppendLine($"{Label("앱 버전")}: {AppBuildVersion}")
            .AppendLine($"{Label("운영체제")}: {RuntimeInformation.OSDescription}")
            .AppendLine($"{Label("프로세스")}: {RuntimeInformation.ProcessArchitecture} / .NET {Environment.Version}")
            .AppendLine()
            .AppendLine(isEnglish ? "[Recent Items Monitor]" : "[최근 항목 감시]")
            .AppendLine($"{Label("상태")}: {FormatMonitorState(monitor)}")
            .AppendLine($"{Label("감시 폴더")}: {monitor.RecentFolder}")
            .AppendLine($"{Label("시작 시각")}: {FormatLocalTime(monitor.StartedUtc)}")
            .AppendLine($"{Label("마지막 전체 스캔")}: {FormatLocalTime(monitor.LastScanCompletedUtc)}")
            .AppendLine($"{Label("마지막 스캔 항목")}: {monitor.LastScanItemCount:N0} {(isEnglish ? "items" : "개")}")
            .AppendLine($"{Label("마지막 스캔 시간")}: {FormatDuration(monitor.LastScanDuration)}")
            .AppendLine($"{Label("마지막 실시간 기록")}: {FormatLocalTime(monitor.LastCaptureUtc)}")
            .AppendLine($"{Label("세션 실시간 기록")}: {monitor.SessionCaptureCount:N0} {(isEnglish ? "captures" : "개")}")
            .AppendLine($"{Label("감시 복구 횟수")}: {monitor.WatcherRecoveryCount:N0} {(isEnglish ? "times" : "회")}")
            .AppendLine($"{Label("Shell MRU 실시간 감시")}: {Label(monitor.IsShellMruWatcherActive ? "사용" : "사용 안 함")}")
            .AppendLine($"{Label("편집기 최근 항목 실시간 감시")}: {Label(monitor.IsEditorRecentWatcherActive ? "사용" : "사용 안 함")}")
            .AppendLine($"{Label("진행 중 작업")}: {monitor.PendingTaskCount:N0}")
            .AppendLine($"{Label("마지막 오류")}: {FormatError(monitor)}")
            .AppendLine()
            .AppendLine(isEnglish ? "[Database]" : "[데이터베이스]")
            .AppendLine($"{Label("경로")}: {DatabasePath}")
            .AppendLine($"{Label("파일 크기")}: {FormatBytes(databaseBytes)}")
            .AppendLine($"{Label("DB 암호화")}: {DatabaseEncryptionStatusText}")
            .AppendLine($"{Label("고유 항목")}: {database.UniqueItems:N0} {(isEnglish ? "items" : "개")}")
            .AppendLine($"{Label("누적 열기 횟수")}: {database.TotalOpenCount:N0} {(isEnglish ? "opens" : "회")}")
            .AppendLine($"{Label("저장된 날짜 이벤트")}: {database.StoredEvents:N0} {(isEnglish ? "events" : "개")}")
            .AppendLine($"{Label("추정 날짜 이벤트")}: {database.EstimatedEvents:N0} {(isEnglish ? "events" : "개")}")
            .AppendLine()
            .AppendLine(isEnglish ? "[Collection sources]" : "[수집원]");
        if (sources.Count == 0)
        {
            builder.AppendLine(Label("기록 없음"));
        }
        else
        {
            foreach (var source in sources)
            {
                builder.AppendLine(isEnglish
                    ? $"{source.Source.DisplayName()}: {source.ItemCount:N0} items " +
                      $"({source.ExactItems:N0} exact, {source.EstimatedItems:N0} estimated) · " +
                      $"{source.OpenCount:N0} opens " +
                      $"(exact {source.ExactOpenCount:N0}, estimated {source.EstimatedOpenCount:N0}) · " +
                      $"{source.EventCount:N0} events ({source.EstimatedEvents:N0} estimated)"
                    : $"{source.Source.DisplayName()}: {source.ItemCount:N0}개 항목 " +
                      $"(정확 {source.ExactItems:N0}, 추정 {source.EstimatedItems:N0}) · " +
                      $"{source.OpenCount:N0}회 열기 " +
                      $"(정확 {source.ExactOpenCount:N0}, 추정 {source.EstimatedOpenCount:N0}) · " +
                      $"{source.EventCount:N0}개 이벤트 (추정 {source.EstimatedEvents:N0})");
            }
        }
        builder.AppendLine()
            .AppendLine(isEnglish ? "[Applications] (top 30)" : "[애플리케이션] (상위 30개)");
        if (applications.Count == 0)
        {
            builder.AppendLine(Label("기록 없음"));
        }
        else
        {
            foreach (var application in applications)
            {
                builder.AppendLine(isEnglish
                    ? $"{application.ApplicationName}: {application.ItemCount:N0} items " +
                      $"({application.ExactItems:N0} exact, {application.EstimatedItems:N0} estimated) · " +
                      $"{application.OpenCount:N0} opens · " +
                      $"{application.LastSeen.ToLocalTime():yyyy-MM-dd HH:mm}"
                    : $"{application.ApplicationName}: {application.ItemCount:N0}개 항목 " +
                      $"(정확 {application.ExactItems:N0}, 추정 {application.EstimatedItems:N0}) · " +
                      $"{application.OpenCount:N0}회 열기 · " +
                      $"{application.LastSeen.ToLocalTime():yyyy-MM-dd HH:mm}");
            }
        }
        builder.AppendLine()
            .AppendLine(isEnglish ? "[Settings]" : "[설정]")
            .AppendLine($"{Label("로그인 시 자동 실행")}: {Label(AutoStartEnabled ? "사용" : "사용 안 함")}")
            .AppendLine($"{Label("이번 실행 설정 복구")}: {(RecoveredFromCorruptSettings ? (isEnglish ? "Occurred" : "발생") : Label("없음"))}");
        if (_autoBackup is not null)
        {
            var autoBackup = _autoBackup.GetStatus();
            builder.AppendLine($"{Label("자동 백업")}: {Label(autoBackup.Enabled ? "사용" : "사용 안 함")}");
            if (autoBackup.Enabled)
            {
                builder.AppendLine($"{Label("최근 자동 백업")}: " +
                                   (autoBackup.LastBackupUtc is { } lastBackup
                                       ? FormatLocalTime(lastBackup)
                                       : Label("없음")));
                builder.AppendLine($"{Label("관리 자동 백업 수")}: {autoBackup.BackupCount:N0} {(isEnglish ? "backups" : "개")}");
                builder.AppendLine($"{Label("마지막 자동 백업 확인")}: " +
                                   (autoBackup.LastCheckUtc is { } lastCheck
                                       ? FormatLocalTime(lastCheck)
                                       : Label("없음")));
                if (autoBackup.LastCheckSucceeded == false)
                {
                    builder.AppendLine($"{Label("마지막 자동 백업 오류")}: {autoBackup.LastFailureType ?? Label("알 수 없음")}");
                }
            }
        }
        if (_autoRetention is not null)
        {
            var autoRetention = _autoRetention.GetStatus();
            builder.AppendLine($"{Label("자동 보존")}: {Label(autoRetention.Enabled ? "사용" : "사용 안 함")}");
            if (autoRetention.Enabled)
            {
                builder.AppendLine($"{Label("마지막 자동 보존 확인")}: " +
                                   (autoRetention.LastCheckUtc is { } lastRetentionCheck
                                       ? FormatLocalTime(lastRetentionCheck)
                                       : Label("없음")));
                builder.AppendLine($"{Label("마지막 자동 보존 삭제")}: " +
                                   (autoRetention.LastCheckSucceeded == true
                                       ? LocalizationManager.Instance.Format(
                                           "항목 {0:N0}개 · 이벤트 {1:N0}개",
                                           "{0:N0} items · {1:N0} events",
                                           autoRetention.LastDeletedItems,
                                           autoRetention.LastDeletedEvents)
                                       : Label("없음")));
                if (autoRetention.LastCheckSucceeded == false)
                {
                    builder.AppendLine($"{Label("마지막 자동 보존 오류")}: {autoRetention.LastFailureType ?? Label("알 수 없음")}");
                }
            }
        }
        builder.AppendLine()
            .AppendLine(isEnglish ? "[File availability]" : "[파일 존재 상태]");
        if (_existenceMonitor is null)
        {
            builder.AppendLine(Label("사용 안 함"));
        }
        else
        {
            var existence = _existenceMonitor.GetStatus();
            builder.AppendLine($"{Label("상태")}: {Label(existence.Started ? "사용" : "사용 안 함")}");
            builder.AppendLine($"{Label("마지막 확인 시각")}: " +
                               (existence.LastCheckUtc is { } existenceCheckedAt
                                   ? FormatLocalTime(existenceCheckedAt)
                                   : Label("없음")));
            builder.AppendLine($"{Label("마지막 확인 항목 수")}: {existence.LastCheckedItems:N0}");
            builder.AppendLine($"{Label("마지막 변경 항목 수")}: {existence.LastChangedItems:N0}");
            builder.AppendLine($"{Label("마지막 오류")}: " +
                               (existence.LastCheckSucceeded == false
                                   ? existence.LastFailureType ?? Label("알 수 없음")
                                   : Label("없음")));
        }
        if (RecoveredFromCorruptSettings)
        {
            builder.AppendLine($"{Label("설정 백업 파일")}: {_settings.RecoveredSettingsBackupPath ?? Label("없음")}");
        }
        builder.AppendLine($"{Label("로그 폴더")}: {_log.LogDirectory}");
        var report = builder.ToString().TrimEnd();
        return maskSensitivePaths ? AppLogService.RedactSensitiveText(report) : report;
    }

    public async Task<bool> SaveDiagnosticsReportAsync(
        string destinationPath,
        bool maskSensitivePaths = true,
        CancellationToken cancellationToken = default)
    {
        var temporaryPath = string.Empty;
        try
        {
            var report = await BuildDiagnosticsReportAsync(maskSensitivePaths, cancellationToken);
            var fullPath = Path.GetFullPath(destinationPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            temporaryPath = fullPath + ".tmp";
            await File.WriteAllTextAsync(
                temporaryPath, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            File.Move(temporaryPath, fullPath, overwrite: true);
            temporaryPath = string.Empty;
            _log.Information("Diagnostics report saved.");
            StatusText = LocalizationManager.Instance.Format(
                "진단 보고서를 저장했습니다: {0}", "Diagnostics report saved: {0}", fullPath);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"Diagnostics report save failed: {ex.GetType().Name}.");
            StatusText = LocalizationManager.Instance.Format(
                "진단 보고서 저장 실패: {0}", "Diagnostics report save failed: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
            return false;
        }
        finally
        {
            if (temporaryPath.Length > 0)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of the temporary report file.
                }
            }
        }
    }

    private void NotifyFilterChipsChanged()
    {
        OnPropertyChanged(nameof(FilterChips));
        OnPropertyChanged(nameof(HasActiveFilters));
        ClearFiltersCommand?.RaiseCanExecuteChanged();
    }

    private void NotifyDatabaseLocationChanged()
    {
        Interlocked.Increment(ref _storageLoadSequence);
        _storageStatistics = null;
        _storageStatisticsFailed = false;
        OnPropertyChanged(nameof(StorageStatisticsText));
        OnPropertyChanged(nameof(DatabasePath));
        OnPropertyChanged(nameof(DatabaseDirectory));
        OnPropertyChanged(nameof(DatabaseSizeText));
        OnPropertyChanged(nameof(IsDatabaseEncrypted));
        OnPropertyChanged(nameof(DatabaseEncryptionStatusText));
    }

    private async Task RefreshAsync()
    {
        IsBusy = true;
        StatusText = "최근 항목을 다시 확인하는 중…";
        try
        {
            var captured = await _monitor.ScanAsync(notifyChanges: false);
            _applicationOptionsDirty = true;
            ResetSearchPage();
            await LoadAsync(CancellationToken.None);
            await LoadActivityAsync(CancellationToken.None);
            StatusText = IsRecordingPaused
                ? "기록을 일시정지했습니다. 저장된 기록을 표시합니다."
                : $"최근 항목 {captured:N0}개를 확인했습니다.";
        }
        catch (Exception ex)
        {
            _log.Error("Manual Recent Items refresh failed.", ex);
            StatusText = $"새로고침 실패: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ResetSearchPage()
    {
        var changed = _pageCursors.Count != 1 || _pageCursors[0] is not null ||
                      _currentPage != 1 || _totalMatches != 0 || _hasNextPage ||
                      _nextPageCursor is not null;
        _pageCursors.Clear();
        _pageCursors.Add(null);
        _currentPage = 1;
        _totalMatches = 0;
        _hasNextPage = false;
        _nextPageCursor = null;
        if (changed)
        {
            RaisePaginationPropertiesChanged();
        }
    }

    private void RaisePaginationPropertiesChanged()
    {
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(TotalMatches));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(HasPagination));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(PageText));
        PreviousPageCommand?.RaiseCanExecuteChanged();
        NextPageCommand?.RaiseCanExecuteChanged();
    }

    private async Task GoToNextPageAsync()
    {
        if (IsBusy || !HasNextPage || _nextPageCursor is null)
        {
            return;
        }

        var cursors = new List<SearchPageCursor?>(_pageCursors) { _nextPageCursor };
        IsBusy = true;
        StatusText = LocalizationManager.Instance.Translate("다음 페이지를 불러오는 중…");
        try
        {
            await LoadAsync(CancellationToken.None, cursorsOverride: cursors);
            StatusText = PageText;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task GoToPreviousPageAsync()
    {
        if (IsBusy || !HasPreviousPage)
        {
            return;
        }

        var cursors = _pageCursors.Take(_pageCursors.Count - 1).ToList();
        if (cursors.Count == 0)
        {
            cursors.Add(null);
        }
        IsBusy = true;
        StatusText = LocalizationManager.Instance.Translate("이전 페이지를 불러오는 중…");
        try
        {
            await LoadAsync(CancellationToken.None, cursorsOverride: cursors);
            StatusText = PageText;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ScheduleReload(bool resetPage = false)
    {
        if (_disposed)
        {
            return;
        }

        if (resetPage)
        {
            ResetSearchPage();
        }
        Interlocked.Increment(ref _loadSequence);
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var token = _searchCancellation.Token;
        var requestStartedTimestamp = Stopwatch.GetTimestamp();

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(140, token);
                await System.Windows.Application.Current.Dispatcher
                    .InvokeAsync(() => LoadAsync(token, requestStartedTimestamp)).Task.Unwrap();
            }
            catch (OperationCanceledException)
            {
                // A newer search superseded this one.
            }
            catch (Exception ex)
            {
                _log.Error("Scheduled search refresh failed.", ex);
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                {
                    return;
                }

                try
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (!_disposed && !token.IsCancellationRequested)
                        {
                            StatusText = $"검색 실패: {ex.Message}";
                        }
                    }).Task;
                }
                catch (Exception dispatchException)
                {
                    _log.Error("Could not report the search refresh failure to the UI.", dispatchException);
                }
            }
        }, token);
    }

    private void ScheduleActivityReload()
    {
        if (_disposed)
        {
            return;
        }

        _activityCancellation?.Cancel();
        _activityCancellation?.Dispose();
        _activityCancellation = new CancellationTokenSource();
        var token = _activityCancellation.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, token);
                await System.Windows.Application.Current.Dispatcher
                    .InvokeAsync(() => LoadActivityAsync(token)).Task.Unwrap();
            }
            catch (OperationCanceledException)
            {
                // 여러 파일 감시 이벤트를 하나의 활동 집계 갱신으로 합친다.
            }
            catch (Exception ex)
            {
                _log.Error("Activity heatmap refresh failed.", ex);
            }
        }, token);
    }

    private async Task LoadActivityAsync(CancellationToken cancellationToken)
    {
        var sequence = Interlocked.Increment(ref _activityLoadSequence);
        const int weekCount = 16;
        var today = DateTime.Today;
        var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        var firstMonday = today.AddDays(-daysSinceMonday - ((weekCount - 1) * 7));
        var range = HistoryDateRangeFactory.CreateLocalCalendarRange(
            firstMonday, today.AddDays(1), "최근 16주");
        var activity = await Task.Run(() => _database.GetDailyActivityAsync(
            range, cancellationToken: cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (sequence != Volatile.Read(ref _activityLoadSequence) || _disposed)
        {
            return;
        }

        var byDate = activity.ToDictionary(day => day.Date.Date);
        var maximumCount = activity.Count == 0 ? 0 : activity.Max(day => day.OpenCount);
        var selectedDate = IsSpecificDateSelected ? SpecificDate?.Date : null;
        var weeks = new List<ActivityWeek>(weekCount);
        for (var weekIndex = 0; weekIndex < weekCount; weekIndex++)
        {
            var days = new List<ActivityDay>(7);
            for (var dayIndex = 0; dayIndex < 7; dayIndex++)
            {
                var date = firstMonday.AddDays((weekIndex * 7) + dayIndex);
                byDate.TryGetValue(date, out var daily);
                var openCount = daily?.OpenCount ?? 0;
                days.Add(new ActivityDay(
                    date,
                    openCount,
                    ActivityLevelCalculator.Calculate(openCount, maximumCount),
                    daily?.ContainsEstimated ?? false,
                    date == today,
                    selectedDate == date,
                    date <= today));
            }

            weeks.Add(new ActivityWeek(days));
        }

        ActivityWeeks = weeks;
        ActivityPeriodText = $"{firstMonday:yyyy.MM.dd} – {today:yyyy.MM.dd}";
        ActivitySummaryText = LocalizationManager.Instance.Format(
            "{0:N0}회 · 활동 {1:N0}일", "{0:N0} opens · {1:N0} active days",
            activity.Sum(day => day.OpenCount), activity.Count);
    }

    private void SelectActivityDate(ActivityDay day)
    {
        if (!day.CanSelect)
        {
            return;
        }

        var date = day.Date.Date;
        var range = DateRanges.First(option => option.IsSpecificDate);
        var dateChanged = _specificDate != date;
        var rangeChanged = _selectedDateRange != range;
        if (dateChanged || rangeChanged)
        {
            // Publish a complete date selection. Binding observers must not see an intermediate range.
            _specificDate = date;
            _selectedDateRange = range;
            if (dateChanged) OnPropertyChanged(nameof(SpecificDate));
            if (rangeChanged)
            {
                OnPropertyChanged(nameof(SelectedDateRange));
                OnPropertyChanged(nameof(IsSpecificDateSelected));
            }
            ClearSavedSearchSelection();
            NotifyFilterChipsChanged();
            UpdateActivitySelection();
            ScheduleReload(resetPage: true);
        }
        StatusText = $"{day.Date:yyyy-MM-dd}에 열었던 파일을 표시합니다.";
    }

    private void UpdateActivitySelection()
    {
        if (ActivityWeeks.Count == 0)
        {
            return;
        }

        var selectedDate = IsSpecificDateSelected ? SpecificDate?.Date : null;
        ActivityWeeks = ActivityWeeks
            .Select(week => new ActivityWeek(week.Days
                .Select(day => day with { IsSelected = day.Date == selectedDate })
                .ToArray()))
            .ToArray();
    }

    private async Task LoadAsync(
        CancellationToken cancellationToken,
        long? requestStartedTimestamp = null,
        IReadOnlyList<SearchPageCursor?>? cursorsOverride = null)
    {
        var loadStartedTimestamp = Stopwatch.GetTimestamp();
        var sequence = Interlocked.Increment(ref _loadSequence);
        if (_applicationOptionsDirty)
        {
            var applicationNames = await _database.GetApplicationNamesAsync(cancellationToken);
            UpdateApplicationOptions(applicationNames);
            _applicationOptionsDirty = false;
        }
        var selectedId = SelectedItem?.Id;
        var searchText = SearchText;
        var dateRange = BuildSelectedDateRange();
        var filters = BuildCurrentFilters();
        var cursors = cursorsOverride is null
            ? new List<SearchPageCursor?>(_pageCursors)
            : cursorsOverride.ToList();
        if (cursors.Count == 0)
        {
            cursors.Add(null);
        }
        var requestedPage = cursors.Count;
        var page = await Task.Run(
            () => _database.SearchPageAsync(searchText, dateRange, ResultsPageSize,
                cursors[^1], cancellationToken, filters),
            cancellationToken);

        if (sequence != Volatile.Read(ref _loadSequence))
        {
            return;
        }

        if (page.Items.Count == 0 && requestedPage > 1)
        {
            if (page.TotalMatches > 0)
            {
                var lastPage = (int)Math.Min(requestedPage - 1,
                    Math.Max(1, (page.TotalMatches + ResultsPageSize - 1) / ResultsPageSize));
                var fallback = cursors.Take(lastPage).ToList();
                if (fallback.Count == 0)
                {
                    fallback.Add(null);
                }
                await LoadAsync(cancellationToken, requestStartedTimestamp ?? loadStartedTimestamp, fallback);
                return;
            }

            await LoadAsync(cancellationToken, requestStartedTimestamp ?? loadStartedTimestamp, [null]);
            return;
        }

        _pageCursors.Clear();
        _pageCursors.AddRange(cursors);
        _currentPage = requestedPage;
        _totalMatches = page.TotalMatches;
        _hasNextPage = page.HasNext;
        _nextPageCursor = page.NextCursor;

        // ItemsSource 자체를 한 번 교체해 페이지 행에서 발생하던 개별 CollectionChanged를 제거한다.
        Items = page.Items;

        if (selectedId is { } id)
        {
            SelectedItem = Items.FirstOrDefault(item => item.Id == id);
        }

        var latencyStartedTimestamp = requestStartedTimestamp ?? loadStartedTimestamp;
        LastSearchLatencyMilliseconds = Stopwatch.GetElapsedTime(latencyStartedTimestamp).TotalMilliseconds;
        if (dateRange is null)
        {
            SummaryText = LocalizationManager.Instance.Format(
                "{0:N0}개 결과  ·  {1:N0}개 항목  ·  누적 {2:N0}회",
                "{0:N0} results  ·  {1:N0} items  ·  {2:N0} total opens",
                page.TotalMatches, page.Stats.UniqueItems, page.Stats.TotalOpenCount);
        }
        else
        {
            var estimatedText = page.ContainsEstimated
                ? "  ·  " + LocalizationManager.Instance.Translate("이전 기록 일부 추정")
                : string.Empty;
            SummaryText = LocalizationManager.Instance.Format(
                              "{0:N0}개 결과  ·  {1} {2:N0}회",
                              "{0:N0} results  ·  {1} {2:N0} opens",
                              page.TotalMatches, dateRange.Label, page.TotalRangeOpenCount) + estimatedText;
        }
        RaisePaginationPropertiesChanged();
    }

    private HistoryFilters BuildCurrentFilters() =>
        new(ExtensionFilter, SelectedExistence.Exists, FolderFilter,
            SelectedSource.Source, SelectedApplication.Value, SelectedApplication.NoApplication);

    private HistoryDateRange? BuildSelectedDateRange()
    {
        if (SelectedDateRange.IsSpecificDate)
        {
            if (SpecificDate is not { } selectedDate)
            {
                return null;
            }

            var start = HistoryDateRangeFactory.NormalizeCalendarDate(selectedDate);
            return HistoryDateRangeFactory.CreateLocalCalendarRange(
                start, start.AddDays(1), start.ToString("yyyy-MM-dd"));
        }

        if (SelectedDateRange.CalendarDayCount is not { } days)
        {
            return null;
        }

        var today = DateTime.Today;
        var startDate = today.AddDays(-(days - 1));
        var label = days == 1 ? "오늘" : SelectedDateRange.Label;
        return HistoryDateRangeFactory.CreateLocalCalendarRange(
            startDate, today.AddDays(1), label);
    }

    private void OnHistoryChanged(object? sender, EventArgs e) =>
        PostToUi(() =>
        {
            _applicationOptionsDirty = true;
            ScheduleReload();
            ScheduleActivityReload();
        }, "recent history refresh");

    private void OnHistoryPruned(object? sender, HistoryDeletionResult result) =>
        PostToUi(() =>
        {
            _applicationOptionsDirty = true;
            ScheduleReload();
            ScheduleActivityReload();
            _ = RefreshStorageStatisticsAsync();
            if (!IsBusy)
            {
                StatusText = LocalizationManager.Instance.Format(
                    "자동 보존 정책으로 기록 {0:N0}개와 열기 이력 {1:N0}개를 정리했습니다.",
                    "Automatic retention removed {0:N0} history items and {1:N0} open events.",
                    result.DeletedItems, result.DeletedEvents);
            }
        }, "automatic retention refresh");

    public void NotifyExistenceChanged() =>
        PostToUi(() => ScheduleReload(), "file existence refresh");

    private void OnMonitorError(object? sender, string message)
    {
        PostToUi(() => StatusText = $"감시 오류: {message}", "monitor error notification");
    }

    private void OnDiagnosticsChanged(object? sender, EventArgs e) =>
        PostToUi(UpdateMonitorStatus, "monitor diagnostics update");

    private void PostToUi(Action action, string operationName)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (_disposed || dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            _ = dispatcher.InvokeAsync(() =>
            {
                if (_disposed || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                {
                    return;
                }

                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    _log.Error($"Could not complete the {operationName} on the UI thread.", ex);
                }
            });
        }
        catch (Exception ex)
        {
            _log.Error($"Could not dispatch the {operationName} to the UI thread.", ex);
        }
    }

    private void UpdateMonitorStatus()
    {
        var diagnostics = _monitor.GetDiagnosticsSnapshot();
        IsMonitorHealthy = diagnostics.IsStarted &&
                           !diagnostics.IsStopping &&
                           !IsRecordingPaused &&
                           diagnostics.IsWatcherActive;
        MonitorStatusText = diagnostics.IsStopping
            ? "기록 종료 중"
            : IsRecordingPaused
                ? "기록 일시정지 중"
                : IsMonitorHealthy
                ? "백그라운드 기록 중"
                : diagnostics.IsStarted
                    ? "감시 복구 필요"
                    : "기록 준비 중";
    }

    private async Task CheckSelectedExistenceAsync()
    {
        if (SelectedItem is not { } item)
        {
            return;
        }

        StatusText = LocalizationManager.Instance.Translate("파일 존재 상태를 확인하는 중…");
        var result = await _database.RefreshExistenceBatchAsync(
            item.Id > 0 ? item.Id - 1 : 0, limit: 1);
        if (result.ChangedItems > 0)
        {
            ScheduleReload();
            StatusText = LocalizationManager.Instance.Translate("파일 존재 상태가 변경되었습니다.");
        }
        else
        {
            StatusText = LocalizationManager.Instance.Translate("파일 존재 상태가 그대로입니다.");
        }
    }

    private void OpenSelected()
    {
        if (SelectedItem is null)
        {
            return;
        }

        var target = RevealTargetResolver.Resolve(SelectedItem.TargetPath);
        if (target.Kind is RevealTargetKind.NotFound or RevealTargetKind.ParentFolder)
        {
            StatusText = LocalizationManager.Instance.Translate("파일을 찾을 수 없습니다.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(target.Path!) { UseShellExecute = true });
            StatusText = LocalizationManager.Instance.Format(
                "{0} 열기", "Open {0}", SelectedItem.DisplayName);
        }
        catch (Exception ex)
        {
            _log.Error("Opening a recent item failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "열 수 없습니다: {0}", "Could not open: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
        }
    }

    private void CopySelectedName()
    {
        if (SelectedItem is not { } item)
        {
            return;
        }

        try
        {
            _copyToClipboard(item.DisplayName);
            StatusText = LocalizationManager.Instance.Translate(
                "항목 이름을 클립보드에 복사했습니다.");
        }
        catch (Exception ex)
        {
            _log.Error("Copying the selected item name failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "이름을 복사하지 못했습니다: {0}", "Could not copy the name: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
        }
    }

    private void CopySelectedPath()
    {
        if (SelectedItem is not { } item)
        {
            return;
        }

        try
        {
            _copyToClipboard(item.TargetPath);
            StatusText = LocalizationManager.Instance.Translate(
                "항목 경로를 클립보드에 복사했습니다.");
        }
        catch (Exception ex)
        {
            _log.Error("Copying the selected item path failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "경로를 복사하지 못했습니다: {0}", "Could not copy the path: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
        }
    }

    private void RevealSelected()
    {
        if (SelectedItem is null)
        {
            return;
        }

        try
        {
            var target = RevealTargetResolver.Resolve(SelectedItem.TargetPath);
            switch (target.Kind)
            {
                case RevealTargetKind.WebAddress:
                    Process.Start(new ProcessStartInfo(target.Path!) { UseShellExecute = true });
                    StatusText = LocalizationManager.Instance.Format(
                        "{0} 웹 주소 열기", "Open web address {0}", SelectedItem.DisplayName);
                    break;
                case RevealTargetKind.Directory:
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target.Path}\"")
                        { UseShellExecute = true });
                    break;
                case RevealTargetKind.File:
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target.Path}\"")
                        { UseShellExecute = true });
                    break;
                case RevealTargetKind.ParentFolder:
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target.Path}\"")
                        { UseShellExecute = true });
                    StatusText = LocalizationManager.Instance.Translate(
                        "파일을 찾을 수 없어 상위 폴더를 열었습니다.");
                    break;
                default:
                    StatusText = LocalizationManager.Instance.Translate("파일 위치를 찾을 수 없습니다.");
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Error("Revealing a recent item failed.", ex);
            StatusText = LocalizationManager.Instance.Format(
                "위치를 열 수 없습니다: {0}", "Could not open location: {0}",
                LocalizationManager.Instance.Translate(ex.Message));
        }
    }

    private static string FormatMonitorState(MonitorDiagnostics monitor)
    {
        if (monitor.IsStopping)
        {
            return LocalizationManager.Instance.Translate("종료 중");
        }
        if (!monitor.IsStarted)
        {
            return LocalizationManager.Instance.Translate("시작 전");
        }
        if (monitor.IsRecordingPaused)
            return LocalizationManager.Instance.Translate("기록 일시정지 중");
        return LocalizationManager.Instance.Translate(monitor.IsWatcherActive ? "정상 감시 중" : "감시기 비활성");
    }

    private static string FormatLocalTime(DateTimeOffset? utc) =>
        utc is null
            ? LocalizationManager.Instance.Translate("기록 없음")
            : utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private static string FormatDuration(TimeSpan? duration) =>
        duration is null
            ? LocalizationManager.Instance.Translate("기록 없음")
            : $"{duration.Value.TotalMilliseconds:N0} ms";

    private static string FormatError(MonitorDiagnostics monitor) =>
        monitor.LastErrorUtc is null
            ? LocalizationManager.Instance.Translate("없음")
            : $"{FormatLocalTime(monitor.LastErrorUtc)} · {monitor.LastErrorMessage}";

    private static long? TryGetFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string FormatBytes(long? bytes)
    {
        if (bytes is null)
        {
            return LocalizationManager.Instance.Translate("확인 불가");
        }
        if (bytes >= 1024L * 1024L * 1024L)
        {
            return $"{bytes.Value / 1024d / 1024d / 1024d:N2} GB";
        }
        if (bytes >= 1024L * 1024L)
        {
            return $"{bytes.Value / 1024d / 1024d:N1} MB";
        }
        return $"{Math.Max(1, bytes.Value / 1024d):N0} KB";
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _activityLoadSequence);
        LocalizationManager.Instance.PropertyChanged -= OnLanguageChanged;
        _monitor.HistoryChanged -= OnHistoryChanged;
        _monitor.MonitorError -= OnMonitorError;
        _monitor.DiagnosticsChanged -= OnDiagnosticsChanged;
        if (_autoRetention is not null)
        {
            _autoRetention.HistoryPruned -= OnHistoryPruned;
            _autoRetention.StatusChanged -= OnAutoRetentionStatusChanged;
        }
        if (_autoBackup is not null)
        {
            _autoBackup.StatusChanged -= OnAutoBackupStatusChanged;
        }
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _activityCancellation?.Cancel();
        _activityCancellation?.Dispose();
        _searchCancellation = null;
        _activityCancellation = null;
        _updateService.Dispose();
    }
}
