using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class SavedSearchViewModelTests
{
    public static async Task VerifyAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "preset-vm");
        var folder = Path.Combine(root, "data");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
        settings.SetRecordingPaused(true);
        var date = DateTime.Today.AddDays(-2);
        var preset = new SavedSearch(Guid.NewGuid(), "Specific", "preset", "txt", true, folder, null, date, true);
        settings.AddSavedSearch(preset);
        var restored = new AppSettingsService(Path.Combine(root, "settings.json"));
        await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
        await database.InitializeAsync();
        RecentItemCandidate Item(string parent, string name, DateTime localDate, string? appName = null)
        {
            var range = HistoryDateRangeFactory.CreateLocalCalendarRange(localDate, localDate.AddDays(1), "test");
            return new(Path.Combine(parent, name), name, Path.GetExtension(name).TrimStart('.'),
                "파일", Path.Combine(root, name + ".lnk"), range.StartUtc.AddHours(12), true,
                CollectionSource.Recent, RecordConfidence.Exact,
                appName is null ? null : "0123456789abcdef",
                appName,
                appName is null ? null : "catalog");
        }
        await database.UpsertManyAsync(new[]
        {
            Item(folder, "preset-first.txt", date, "Demo App"), Item(folder, "preset-second.txt", date.AddDays(1)),
            Item(folder, "preset-first.pdf", date), Item(root, "preset-outside.txt", date)
        });
        var log = new AppLogService(Path.Combine(root, "logs"));
        await using var monitor = new RecentItemsMonitor(database, new ShortcutResolver(), recent, log, restored);
        await using var retentionService = new AutoRetentionService(database, restored, log);
        using var vm = new MainViewModel(database, monitor, new AutoStartService(), restored, log, retentionService);
        await vm.InitializeAsync();
        var expectedVersion = typeof(MainViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Check(vm.AppBuildVersion == expectedVersion && vm.AppVersionText == "v" + expectedVersion.Split('+', 2)[0],
            "메인 화면 버전 표시가 앱 빌드 정보와 일치하지 않습니다.");
        var diagnosticsReport = await vm.BuildDiagnosticsReportAsync();
        Check(diagnosticsReport.Contains(vm.AppBuildVersion, StringComparison.Ordinal),
            "진단 보고서가 메인 화면과 다른 앱 버전을 사용합니다.");
        var maskedDiagnosticsReport = await vm.BuildDiagnosticsReportAsync(maskSensitivePaths: true);
        Check(maskedDiagnosticsReport.Contains("<path>", StringComparison.Ordinal) &&
              maskedDiagnosticsReport.Contains(vm.AppBuildVersion, StringComparison.Ordinal) &&
              !maskedDiagnosticsReport.Contains(root, StringComparison.OrdinalIgnoreCase) &&
              !maskedDiagnosticsReport.Contains(vm.DatabasePath, StringComparison.OrdinalIgnoreCase) &&
              diagnosticsReport.Contains(vm.DatabasePath, StringComparison.OrdinalIgnoreCase),
            "진단 보고서 경로 가리기가 경로를 마스킹하지 않았거나 정상 정보를 손상했습니다.");
        Check((diagnosticsReport.Contains("[수집원]", StringComparison.Ordinal) ||
               diagnosticsReport.Contains("[Collection sources]", StringComparison.Ordinal)) &&
              (diagnosticsReport.Contains("최근 항목", StringComparison.Ordinal) ||
               diagnosticsReport.Contains("Recent items", StringComparison.Ordinal)),
            "진단 보고서에 수집원별 통계가 없습니다.");
        Check(diagnosticsReport.Contains("[애플리케이션]", StringComparison.Ordinal) &&
              diagnosticsReport.Contains("Demo App", StringComparison.Ordinal),
            "진단 보고서에 애플리케이션별 통계가 없습니다.");
        var integrityText = await vm.CheckDatabaseIntegrityAsync();
        Check(integrityText.Contains("DB 무결성: 통과", StringComparison.Ordinal) &&
              integrityText.Contains("검색 인덱스: 정상", StringComparison.Ordinal) &&
              integrityText.Contains("암호화되지 않음", StringComparison.Ordinal) &&
              integrityText.Contains("스키마 v7", StringComparison.Ordinal),
            "화면 모델 DB 무결성 검사 요약이 올바르지 않습니다.");
        var rebuildText = await vm.RebuildSearchIndexAsync();
        Check(rebuildText.Contains("검색 인덱스 재구축 완료", StringComparison.Ordinal) &&
              rebuildText.Contains("항목 4개", StringComparison.Ordinal) &&
              (await database.SearchAsync("preset", null)).Count == 4,
            "화면 모델 검색 인덱스 재구축이 데이터를 유지하지 못했습니다.");
        Check(restored.Theme == "dark" && vm.SelectedTheme == "dark" &&
              vm.ThemeOptions.Any(option => option.Code == "dark" && option.Label == "다크") &&
              vm.ThemeOptions.Any(option => option.Code == "light" && option.Label == "라이트"),
            "기본 테마 설정 또는 선택 목록이 올바르지 않습니다.");
        vm.SelectedTheme = "light";
        var lightThemeSettings = new AppSettingsService(Path.Combine(root, "settings.json"));
        Check(vm.SelectedTheme == "light" && lightThemeSettings.Theme == "light" &&
              ThemeManager.CurrentTheme == "light" && ThemeManager.IsLight &&
              System.Windows.Application.Current?.Resources["PageBrush"] is
                  System.Windows.Media.SolidColorBrush lightPage &&
              lightPage.Color == System.Windows.Media.Color.FromRgb(0xF4, 0xF6, 0xFA),
            "라이트 테마 적용이 설정과 리소스에 반영되지 않았습니다.");
        vm.SelectedTheme = "dark";
        var darkThemeSettings = new AppSettingsService(Path.Combine(root, "settings.json"));
        Check(vm.SelectedTheme == "dark" && darkThemeSettings.Theme == "dark" &&
              ThemeManager.CurrentTheme == "dark" && !ThemeManager.IsLight &&
              System.Windows.Application.Current?.Resources["PageBrush"] is
                  System.Windows.Media.SolidColorBrush darkPage &&
              darkPage.Color == System.Windows.Media.Color.FromRgb(0x0C, 0x0C, 0x10),
            "다크 테마 복원이 설정과 리소스에 반영되지 않았습니다.");
        var notifications = new List<string?>();
        Func<bool>? consistent = null;
        var intermediateState = false;
        vm.PropertyChanged += (_, e) =>
        {
            notifications.Add(e.PropertyName);
            if (consistent is not null) intermediateState |= !consistent();
        };

        consistent = () => vm.SearchText == "preset" && vm.ExtensionFilter == "txt" &&
            vm.SelectedExistence.Exists == true && vm.FolderFilter == folder && vm.SpecificDate == date && vm.IsSpecificDateSelected;
        vm.SelectedSavedSearch = vm.SavedSearches.Single();
        Check(vm.HasSelectedSavedSearch &&
              !intermediateState && consistent() && vm.SelectedSavedSearch == preset,
            "저장 검색이 일부 조건만 적용된 상태를 알림으로 노출했습니다.");
        Check(notifications.Count(name => name == nameof(MainViewModel.FilterChips)) == 1 &&
              notifications.Count(name => name == nameof(MainViewModel.ActivityWeeks)) == 1 && vm.FilterChips.Count == 4,
            "저장 검색 적용이 필터·선택 알림을 중복 발생시켰습니다.");
        await WaitUntilAsync(() => vm.Items.Count == 1 && vm.Items[0].DisplayName == "preset-first.txt");
        Check(notifications.Count(name => name == nameof(MainViewModel.Items)) == 1,
            "저장 검색 적용이 결과를 중복 갱신했습니다.");
        consistent = null;

        vm.RemoveFilterCommand.Execute(vm.FilterChips.Single(chip => chip.Key == "extension"));
        await WaitUntilAsync(() => vm.Items.Count == 2);
        Check(vm.SearchText == "preset" && vm.FolderFilter == folder && vm.SelectedExistence.Exists == true &&
              vm.IsSpecificDateSelected && vm.SelectedSavedSearch is null &&
              !vm.HasSelectedSavedSearch && vm.FilterChips.Count == 3,
            "필터 칩 개별 해제가 다른 조건 또는 저장 검색 선택을 잘못 유지했습니다.");

        notifications.Clear();
        consistent = () => vm.SearchText == "preset" && vm.ExtensionFilter == string.Empty &&
            vm.SelectedExistence.Exists is null && vm.FolderFilter == string.Empty && !vm.IsSpecificDateSelected;
        vm.ClearFiltersCommand.Execute(null);
        Check(!intermediateState && consistent() && vm.FilterChips.Count == 0,
            "필터 초기화가 중간 상태를 노출하거나 검색어를 삭제했습니다.");
        Check(notifications.Count(name => name == nameof(MainViewModel.FilterChips)) == 1 &&
              notifications.Count(name => name == nameof(MainViewModel.ActivityWeeks)) == 1,
            "필터 초기화가 필터·선택 알림을 중복 발생시켰습니다.");
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(notifications.Count(name => name == nameof(MainViewModel.Items)) == 1,
            "필터 초기화가 결과를 중복 갱신했습니다.");
        consistent = null;
        notifications.Clear();
        vm.ClearFiltersCommand.Execute(null);
        await Task.Delay(300);
        Check(notifications.Count == 0, "같은 필터 초기화가 불필요한 갱신을 발생시켰습니다.");

        var relative = preset with { Id = Guid.NewGuid(), Name = "Relative", Extension = "pdf", Exists = null,
            Folder = string.Empty, CalendarDayCount = 7, SpecificDate = null, IsSpecificDate = false };
        vm.SelectedSavedSearch = relative;
        await WaitUntilAsync(() => vm.Items.Count == 1 && vm.Items[0].DisplayName == "preset-first.pdf");
        Check(vm.SelectedDateRange.CalendarDayCount == 7 && !vm.IsSpecificDateSelected,
            "상대 기간 저장 검색이 실제 화면 모델에 적용되지 않았습니다.");
        vm.SelectedSavedSearch = relative with { Id = Guid.NewGuid(), CalendarDayCount = 14, Extension = string.Empty };
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(vm.SelectedDateRange == vm.DateRanges[0], "지원하지 않는 저장 기간이 전체 기간으로 복구되지 않았습니다.");

        vm.SelectedSavedSearch = preset;
        await WaitUntilAsync(() => vm.Items.Count == 1 && vm.Items[0].DisplayName == "preset-first.txt");
        var missingDate = preset with { Id = Guid.NewGuid(), SpecificDate = null };
        vm.SelectedSavedSearch = missingDate;
        await WaitUntilAsync(() => vm.Items.Count == 0);
        Check(vm.SpecificDate == DateTime.Today && vm.IsSpecificDateSelected,
            "날짜가 없는 저장 검색이 오늘 날짜로 복구되지 않았습니다.");

        notifications.Clear();
        vm.SelectedSavedSearch = missingDate;
        await Task.Delay(300);
        Check(notifications.Count == 0, "같은 저장 검색을 다시 적용할 때 불필요한 갱신이 발생했습니다.");

        var extremeDate = preset with { Id = Guid.NewGuid(), SpecificDate = DateTime.MaxValue };
        vm.SelectedSavedSearch = extremeDate;
        Check(vm.SpecificDate == DateTime.Today && vm.IsSpecificDateSelected &&
              vm.FilterChips.Any(chip => chip.Key == "date"),
            "저장 검색의 경계를 벗어난 날짜가 오늘로 보정되지 않았습니다.");
        await Task.Delay(300);
        Check(!vm.StatusText.StartsWith("검색 실패:", StringComparison.Ordinal),
            "경계를 벗어난 저장 검색 날짜 적용이 검색 오류를 발생시켰습니다.");
        vm.SpecificDate = date;
        Check(vm.SpecificDate == date, "정상 날짜가 날짜 선택기에 반영되지 않았습니다.");
        vm.SpecificDate = DateTime.MinValue;
        Check(vm.SpecificDate == DateTime.Today,
            "날짜 선택기의 경계를 벗어난 날짜가 오늘로 보정되지 않았습니다.");

        vm.SelectedSavedSearch = preset;
        vm.ClearFiltersCommand.Execute(null);
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(vm.SelectedSavedSearch is null && vm.FilterChips.Count == 0 && vm.SearchText == "preset",
            "빠른 저장 검색·필터 초기화 뒤 이전 검색 조건이 복구됐습니다.");
        vm.SelectedSavedSearch = preset;
        await WaitUntilAsync(() => vm.Items.Count == 1 && vm.Items[0].DisplayName == "preset-first.txt");
        vm.SelectedSavedSearch = relative with
        {
            Id = Guid.NewGuid(), SearchText = null!, Extension = null!, Folder = null!, CalendarDayCount = null
        };
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(vm.SearchText == string.Empty && vm.ExtensionFilter == string.Empty && vm.FolderFilter == string.Empty,
            "누락된 저장 검색 문자열이 빈 조건으로 복구되지 않았습니다.");

        var multiPreset = preset with { Id = Guid.NewGuid(), Name = "Multiple extensions", Extension = "*.TXT, .pdf; txt" };
        settings.AddSavedSearch(multiPreset);
        var multiRestored = new AppSettingsService(Path.Combine(root, "settings.json"));
        vm.SelectedSavedSearch = multiRestored.SavedSearches.Single(item => item.Id == multiPreset.Id);
        await WaitUntilAsync(() => vm.Items.Count == 2 && vm.Items.Any(item => item.Extension.Equals("pdf", StringComparison.OrdinalIgnoreCase)));
        Check(vm.ExtensionFilter == multiPreset.Extension && vm.FilterChips.Count(chip => chip.Key == "extension") == 1,
            "다중 확장자 저장 검색 또는 필터 칩이 유지되지 않았습니다.");
        vm.RemoveFilterCommand.Execute(vm.FilterChips.Single(chip => chip.Key == "extension"));
        Check(vm.ExtensionFilter == string.Empty && vm.SelectedSavedSearch is null,
            "확장자 칩이 다중 확장자 목록 전체를 해제하지 않았습니다.");

        var sourcePreset = preset with
        {
            Id = Guid.NewGuid(),
            Name = "Source",
            Extension = string.Empty,
            Exists = null,
            Folder = string.Empty,
            CalendarDayCount = null,
            SpecificDate = null,
            IsSpecificDate = false,
            CollectionSource = CollectionSource.Recent
        };
        settings.AddSavedSearch(sourcePreset);
        var sourceRestored = new AppSettingsService(Path.Combine(root, "settings.json"));
        vm.SelectedSavedSearch = sourceRestored.SavedSearches.Single(item => item.Id == sourcePreset.Id);
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(vm.SelectedSource.Source == CollectionSource.Recent &&
              vm.FilterChips.Count(chip => chip.Key == "source") == 1,
            "저장 검색의 수집원 조건이 화면 모델에 적용되지 않았습니다.");
        vm.SelectedSource = vm.SourceOptions.Single(option => option.Source == CollectionSource.JumpList);
        await WaitUntilAsync(() => vm.Items.Count == 0);
        Check(vm.SelectedSource.Source == CollectionSource.JumpList && vm.SelectedSavedSearch is null,
            "수집원 변경이 저장 검색 선택을 해제하거나 결과를 갱신하지 못했습니다.");
        vm.RemoveFilterCommand.Execute(vm.FilterChips.Single(chip => chip.Key == "source"));
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(vm.SelectedSource.Source is null && vm.FilterChips.All(chip => chip.Key != "source"),
            "수집원 필터 칩 해제가 전체 출처로 복구되지 않았습니다.");
        Check(vm.SourceOptions.Any(option => option.Source == CollectionSource.OpenSave) &&
              vm.SourceOptions.Any(option => option.Source == CollectionSource.Editor) &&
              vm.SourceOptions.Any(option => option.Source == CollectionSource.LastVisited) &&
              vm.SourceOptions.Any(option => option.Source == CollectionSource.Uri),
            "출처 필터 목록에 Open/Save·편집기·LastVisited 또는 URI 수집원이 없습니다.");

        Check(vm.ApplicationOptions.Any(option => option.Value == "Demo App"),
            "애플리케이션 필터 목록에 저장된 앱 이름이 없습니다.");
        var applicationPreset = preset with
        {
            Id = Guid.NewGuid(),
            Name = "Application",
            Extension = string.Empty,
            Exists = null,
            Folder = string.Empty,
            CalendarDayCount = null,
            SpecificDate = null,
            IsSpecificDate = false,
            CollectionSource = null,
            ApplicationName = "Demo App"
        };
        settings.AddSavedSearch(applicationPreset);
        var applicationRestored = new AppSettingsService(Path.Combine(root, "settings.json"));
        vm.SelectedSavedSearch = applicationRestored.SavedSearches.Single(
            item => item.Id == applicationPreset.Id);
        await WaitUntilAsync(() => vm.Items.Count == 1 && vm.Items[0].DisplayName == "preset-first.txt");
        Check(vm.SelectedApplication.Value == "Demo App" &&
              vm.FilterChips.Count(chip => chip.Key == "application") == 1,
            "저장 검색의 애플리케이션 조건이 화면 모델에 적용되지 않았습니다.");
        vm.SelectedItem = vm.Items.Single();
        var itemDetailsReport = await vm.BuildSelectedItemDetailsReportAsync();
        Check(itemDetailsReport.Contains("preset-first.txt", StringComparison.Ordinal) &&
              itemDetailsReport.Contains("[수집원]", StringComparison.Ordinal) &&
              itemDetailsReport.Contains("Demo App", StringComparison.Ordinal) &&
              itemDetailsReport.Contains("최초 관측", StringComparison.Ordinal),
            "선택한 항목의 수집원별 상세 보고서가 올바르지 않습니다.");
        vm.SelectedApplication = new ApplicationFilterOption("Missing App", "Missing App");
        await WaitUntilAsync(() => vm.Items.Count == 0);
        Check(vm.SelectedSavedSearch is null,
            "애플리케이션 변경이 저장 검색 선택을 해제하지 못했습니다.");
        vm.RemoveFilterCommand.Execute(vm.FilterChips.Single(chip => chip.Key == "application"));
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(vm.SelectedApplication.Value == string.Empty &&
              vm.FilterChips.All(chip => chip.Key != "application"),
            "애플리케이션 필터 칩 해제가 전체 앱으로 복구되지 않았습니다.");

        var noApplicationPreset = preset with
        {
            Id = Guid.NewGuid(),
            Name = "No application",
            Extension = string.Empty,
            Exists = null,
            Folder = string.Empty,
            CalendarDayCount = null,
            SpecificDate = null,
            IsSpecificDate = false,
            CollectionSource = null,
            ApplicationName = string.Empty,
            NoApplication = true
        };
        settings.AddSavedSearch(noApplicationPreset);
        var noApplicationRestored = new AppSettingsService(Path.Combine(root, "settings.json"));
        vm.SelectedSavedSearch = noApplicationRestored.SavedSearches.Single(
            item => item.Id == noApplicationPreset.Id);
        await WaitUntilAsync(() => vm.Items.Count == 3);
        Check(vm.SelectedApplication.NoApplication &&
              vm.FilterChips.Count(chip => chip.Key == "application") == 1,
            "앱 없음 저장 검색이 화면 모델에 적용되지 않았습니다.");
        vm.RemoveFilterCommand.Execute(vm.FilterChips.Single(chip => chip.Key == "application"));
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(!vm.SelectedApplication.NoApplication &&
              vm.SelectedApplication.Value == string.Empty,
            "앱 없음 필터 칩 해제가 전체 앱으로 복구되지 않았습니다.");

        vm.SearchText = string.Empty;
        vm.ClearFiltersCommand.Execute(null);
        await WaitUntilAsync(() => vm.Items.Count == 4 && vm.FilterChips.Count == 0);
        Check(!vm.HasActiveHistoryFilter && !vm.DeleteHistoryCommand.CanExecute(null) &&
              !vm.HasActiveFilters && !vm.ClearFiltersCommand.CanExecute(null),
            "선택과 검색 조건·필터가 없을 때 초기화·기록 삭제 명령이 활성화되었습니다.");
        vm.SearchText = "preset";
        Check(vm.HasActiveHistoryFilter && vm.DeleteHistoryCommand.CanExecute(null) &&
              !vm.HasActiveFilters && !vm.ClearFiltersCommand.CanExecute(null),
            "검색어만 있을 때 필터 초기화 명령이 활성화되었거나 기록 삭제 명령이 비활성화되었습니다.");
        vm.SearchText = string.Empty;
        Check(!vm.HasActiveHistoryFilter && !vm.DeleteHistoryCommand.CanExecute(null),
            "검색어를 지운 뒤 기록 삭제 명령이 비활성화되지 않았습니다.");
        vm.ExtensionFilter = "txt";
        Check(vm.HasActiveHistoryFilter && vm.DeleteHistoryCommand.CanExecute(null) &&
              vm.HasActiveFilters && vm.ClearFiltersCommand.CanExecute(null),
            "확장자 필터만 있을 때 기록 삭제 또는 필터 초기화 명령이 활성화되지 않았습니다.");
        await WaitUntilAsync(() => vm.Items.Count == 3);
        vm.ExtensionFilter = string.Empty;
        await WaitUntilAsync(() => vm.Items.Count == 4 && vm.FilterChips.Count == 0);
        Check(!vm.DeleteHistoryCommand.CanExecute(null) && !vm.ClearFiltersCommand.CanExecute(null),
            "필터를 지운 뒤 기록 삭제 또는 필터 초기화 명령이 비활성화되지 않았습니다.");
        vm.SelectedDateRange = vm.DateRanges[1];
        Check(vm.HasActiveHistoryFilter && vm.DeleteHistoryCommand.CanExecute(null),
            "기간 필터만 있을 때 기록 삭제 명령이 활성화되지 않았습니다.");
        vm.SelectedDateRange = vm.DateRanges[0];
        await WaitUntilAsync(() => vm.Items.Count == 4 && vm.FilterChips.Count == 0);
        Check(!vm.DeleteHistoryCommand.CanExecute(null),
            "기간 필터를 해제한 뒤 기록 삭제 명령이 비활성화되지 않았습니다.");
        vm.SelectedItem = vm.Items[0];
        Check(!vm.HasActiveHistoryFilter && vm.DeleteHistoryCommand.CanExecute(null),
            "항목 선택만 있을 때 기록 삭제 명령이 활성화되지 않았습니다.");
        vm.SelectedItem = null;
        Check(!vm.HasActiveHistoryFilter && !vm.DeleteHistoryCommand.CanExecute(null),
            "항목 선택을 해제한 뒤 기록 삭제 명령이 비활성화되지 않았습니다.");

        Check(!vm.AutoRetentionEnabled && vm.AutoRetentionDays == 0 && vm.AutoRetentionMaxItems == 0 &&
              vm.AutoRetentionDayOptions.Any(option => option.Value == 0 && option.Label == "제한 없음") &&
              vm.AutoRetentionItemOptions.Any(option => option.Value == 5_000 && option.Label.Contains("5,000")),
            "자동 보존 기본 상태 또는 선택 목록이 올바르지 않습니다.");
        vm.AutoRetentionEnabled = true;
        Check(vm.AutoRetentionEnabled && vm.AutoRetentionDays == AppSettingsService.DefaultAutoRetentionDays &&
              vm.AutoRetentionMaxItems == 0 &&
              vm.AutoRetentionDayOptions.Any(option => option.Value == vm.AutoRetentionDays),
            "자동 보존을 켤 때 기본 보존 기간이 적용되지 않았습니다.");
        vm.AutoRetentionDays = 30;
        vm.AutoRetentionMaxItems = 5_000;
        var retentionReloaded = new AppSettingsService(Path.Combine(root, "settings.json"));
        Check(vm.AutoRetentionEnabled && vm.AutoRetentionDays == 30 && vm.AutoRetentionMaxItems == 5_000 &&
              retentionReloaded.AutoRetentionEnabled && retentionReloaded.AutoRetentionDays == 30 &&
              retentionReloaded.AutoRetentionMaxItems == 5_000,
            "자동 보존 설정 변경이 저장되지 않았습니다.");
        vm.AutoRetentionEnabled = false;
        Check(!vm.AutoRetentionEnabled && vm.AutoRetentionDays == 30 && vm.AutoRetentionMaxItems == 5_000,
            "자동 보존을 끄면 기존 기간·개수 선택이 유지되지 않았습니다.");
        vm.AutoRetentionDays = 0;
        vm.AutoRetentionMaxItems = 0;
        Check(!vm.AutoRetentionEnabled && vm.AutoRetentionDays == 0 && vm.AutoRetentionMaxItems == 0,
            "꺼진 자동 보존의 제한을 제한 없음으로 되돌리지 못했습니다.");

        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            vm.ExtensionFilter = "txt";
            vm.SelectedExistence = vm.ExistenceOptions.Single(option => option.Exists == true);
            vm.SelectedSource = vm.SourceOptions.Single(option => option.Source == CollectionSource.Recent);
            vm.SelectedApplication = vm.ApplicationOptions.Single(option => option.Value == "Demo App");
            Check(vm.FilterChips.Single(chip => chip.Key == "extension").Label == "Extension: txt ×",
                "영어 확장자 필터 칩이 번역되지 않았습니다.");
            Check(vm.FilterChips.Single(chip => chip.Key == "exists").Label.StartsWith(
                      "Status: ", StringComparison.Ordinal),
                "영어 상태 필터 칩이 번역되지 않았습니다.");
            Check(vm.FilterChips.Single(chip => chip.Key == "source").Label.StartsWith(
                      "Source: ", StringComparison.Ordinal),
                "영어 수집원 필터 칩이 번역되지 않았습니다.");
            Check(vm.FilterChips.Single(chip => chip.Key == "application").Label.StartsWith(
                      "Application: ", StringComparison.Ordinal),
                "영어 앱 필터 칩이 번역되지 않았습니다.");
            Check(vm.AutoRetentionDayOptions.Single(option => option.Value == 0).Label == "No limit" &&
                  vm.AutoRetentionDayOptions.Single(option => option.Value == 7).Label == "7 days" &&
                  vm.AutoRetentionItemOptions.Single(option => option.Value == 5_000).Label == "5,000 items",
                "영어 자동 보존 선택 목록이 번역되지 않았습니다.");
            Check(vm.ThemeOptions.Single(option => option.Code == "dark").Label == "Dark" &&
                  vm.ThemeOptions.Single(option => option.Code == "light").Label == "Light",
                "영어 테마 선택 목록이 번역되지 않았습니다.");
            var englishDiagnosticsReport = await vm.BuildDiagnosticsReportAsync();
            Check(englishDiagnosticsReport.Contains("FindHistory Diagnostics", StringComparison.Ordinal) &&
                  englishDiagnosticsReport.Contains("Not recorded", StringComparison.Ordinal) &&
                  !englishDiagnosticsReport.Contains("기록 없음", StringComparison.Ordinal) &&
                  !englishDiagnosticsReport.Contains("최근 항목 감시", StringComparison.Ordinal) &&
                  !englishDiagnosticsReport.Contains("개 항목", StringComparison.Ordinal),
                "영어 진단 보고서에 번역되지 않은 문구가 남아 있습니다.");
            var maskedEnglishDiagnosticsReport = await vm.BuildDiagnosticsReportAsync(maskSensitivePaths: true);
            Check(maskedEnglishDiagnosticsReport.Contains("FindHistory Diagnostics", StringComparison.Ordinal) &&
                  maskedEnglishDiagnosticsReport.Contains("<path>", StringComparison.Ordinal) &&
                  !maskedEnglishDiagnosticsReport.Contains(root, StringComparison.OrdinalIgnoreCase),
                "영어 진단 보고서 경로 가리기가 올바르지 않습니다.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("ko");
            vm.ClearFiltersCommand.Execute(null);
            await WaitUntilAsync(() => vm.FilterChips.Count == 0);
        }
        Check(vm.AutoRetentionDayOptions.Single(option => option.Value == 0).Label == "제한 없음" &&
              vm.AutoRetentionDayOptions.Single(option => option.Value == 7).Label == "7일" &&
              vm.ThemeOptions.Single(option => option.Code == "light").Label == "라이트",
            "한국어 자동 보존 또는 테마 선택 목록이 복원되지 않았습니다.");

        await WaitUntilAsync(() => vm.Items.Count == 4);
        await database.UpsertAsync(new RecentItemCandidate(
            Path.Combine(root, "retention-old.txt"), "retention-old.txt", "TXT", "파일",
            Path.Combine(root, "retention-old.lnk"),
            new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), true));
        vm.SearchText = "retention-old";
        await WaitUntilAsync(() => vm.Items.Count == 1 && vm.Items[0].DisplayName == "retention-old.txt");
        vm.AutoRetentionEnabled = true;
        await WaitUntilAsync(() => vm.Items.Count == 0);
        Check((await database.SearchAsync("retention-old", null)).Count == 0 &&
              vm.AutoRetentionEnabled && vm.AutoRetentionDays == AppSettingsService.DefaultAutoRetentionDays &&
              restored.AutoRetentionEnabled,
            "설정 변경으로 자동 보존이 실행된 뒤 기록 정리·설정 상태가 올바르지 않습니다.");
        vm.SearchText = string.Empty;
        await WaitUntilAsync(() => vm.Items.Count == 4);
        Check(await vm.ApplyAutoRetentionAsync() && vm.StatusText == "정리할 오래된 기록이 없습니다." &&
              vm.Items.Count == 4,
            "수동 자동 보존 정리가 빈 결과를 올바르게 보고하거나 최근 기록을 삭제했습니다.");
        vm.AutoRetentionEnabled = false;
        vm.AutoRetentionDays = 0;
        vm.AutoRetentionMaxItems = 0;
        Check(!restored.AutoRetentionEnabled && restored.AutoRetentionDays == 0 &&
              restored.AutoRetentionMaxItems == 0,
            "자동 보존 통합 테스트 정리가 설정을 되돌리지 않았습니다.");

        Check(!vm.IsDatabaseEncrypted && vm.DatabaseEncryptionStatusText == "암호화되지 않음",
            "새 DB의 화면 모델 암호화 상태가 올바르지 않습니다.");
        var encryptionNotifications = new List<string?>();
        vm.PropertyChanged += (_, e) => encryptionNotifications.Add(e.PropertyName);
        Check(await vm.EnableDatabaseEncryptionAsync() && vm.IsDatabaseEncrypted &&
              vm.DatabaseEncryptionStatusText == "암호화됨 (SQLCipher · DPAPI 키)" &&
              DatabaseKeyFile.Exists(database.DatabasePath) &&
              encryptionNotifications.Contains(nameof(MainViewModel.IsDatabaseEncrypted)),
            "화면 모델 DB 암호화 활성화가 상태와 알림을 갱신하지 못했습니다.");
        var encryptedIntegrityText = await vm.CheckDatabaseIntegrityAsync();
        Check(encryptedIntegrityText.Contains("암호화됨 · 키 파일 있음", StringComparison.Ordinal) &&
              encryptedIntegrityText.Contains("검색 인덱스: 정상", StringComparison.Ordinal),
            "화면 모델 암호화 DB 무결성 검사 요약이 올바르지 않습니다.");
        var encryptedDiagnostics = await vm.BuildDiagnosticsReportAsync();
        Check(encryptedDiagnostics.Contains("DB 암호화", StringComparison.Ordinal) &&
              encryptedDiagnostics.Contains("SQLCipher", StringComparison.Ordinal) &&
              (await database.SearchAsync("preset", null)).Count == 4,
            "DB 암호화 후 진단 보고서 또는 검색이 올바르지 않습니다.");
        Check(await vm.DisableDatabaseEncryptionAsync() && !vm.IsDatabaseEncrypted &&
              vm.DatabaseEncryptionStatusText == "암호화되지 않음" &&
              !DatabaseKeyFile.Exists(database.DatabasePath) &&
              (await database.SearchAsync("preset", null)).Count == 4,
            "화면 모델 DB 암호화 해제가 상태와 데이터를 올바르게 유지하지 못했습니다.");
        var decryptedDiagnostics = await vm.BuildDiagnosticsReportAsync();
        Check(decryptedDiagnostics.Contains("암호화되지 않음", StringComparison.Ordinal),
            "DB 암호화 해제 후 진단 보고서가 상태를 반영하지 않았습니다.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("저장 검색 화면 모델 갱신 시간 초과");
            await Task.Delay(20);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
