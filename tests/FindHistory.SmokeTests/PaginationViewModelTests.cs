using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class PaginationViewModelTests
{
    public static async Task VerifyAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "paging-vm");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
        settings.SetRecordingPaused(true);
        var log = new AppLogService(Path.Combine(root, "logs"));
        await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
        await database.InitializeAsync();
        var baseTime = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var candidates = Enumerable.Range(0, MainViewModel.ResultsPageSize + 5).Select(index =>
        {
            var name = $"page-item-{index:D3}.txt";
            return new RecentItemCandidate(
                Path.Combine(root, "items", $"folder-{index % 10}", name),
                name,
                "TXT",
                "파일",
                Path.Combine(root, "links", name + ".lnk"),
                baseTime.AddMinutes(index),
                true);
        }).ToArray();
        await database.UpsertManyAsync(candidates);
        await using var monitor = new RecentItemsMonitor(
            database, new ShortcutResolver(), recent, log, settings,
            additionalSourceCollector: new FixedHistorySourceCollector([]));
        using var vm = new MainViewModel(database, monitor, new AutoStartService(), settings, log);
        await vm.InitializeAsync();
        await WaitUntilAsync(() => vm.Items.Count == MainViewModel.ResultsPageSize);
        Check(vm.CurrentPage == 1 && vm.TotalMatches == 505 && vm.TotalPages == 2 &&
              vm.HasPagination && !vm.HasPreviousPage && vm.HasNextPage &&
              vm.PageText == "1 / 2 페이지" &&
              !vm.PreviousPageCommand.CanExecute(null) && vm.NextPageCommand.CanExecute(null) &&
              vm.Items[0].DisplayName == "page-item-504.txt" &&
              vm.Items[^1].DisplayName == "page-item-005.txt",
            "페이지 화면 모델의 첫 페이지 상태·명령·항목이 올바르지 않습니다.");
        var firstPageIds = vm.Items.Select(item => item.Id).ToHashSet();
        await vm.NextPageCommand.ExecuteAsync();
        Check(vm.CurrentPage == 2 && vm.Items.Count == 5 &&
              vm.Items.Select(item => item.DisplayName).SequenceEqual(
                  ["page-item-004.txt", "page-item-003.txt", "page-item-002.txt",
                   "page-item-001.txt", "page-item-000.txt"]) &&
              vm.HasPreviousPage && !vm.HasNextPage && vm.HasPagination &&
              vm.PreviousPageCommand.CanExecute(null) && !vm.NextPageCommand.CanExecute(null) &&
              vm.Items.All(item => !firstPageIds.Contains(item.Id)),
            "다음 페이지 이동이 커서·항목·명령 상태를 올바르게 갱신하지 않았습니다.");
        await vm.PreviousPageCommand.ExecuteAsync();
        Check(vm.CurrentPage == 1 && vm.Items.Count == MainViewModel.ResultsPageSize &&
              vm.Items[0].DisplayName == "page-item-504.txt" &&
              vm.Items.Select(item => item.Id).ToHashSet().SetEquals(firstPageIds) &&
              !vm.HasPreviousPage && vm.HasNextPage,
            "이전 페이지 이동이 첫 페이지를 복원하지 않았습니다.");

        await vm.NextPageCommand.ExecuteAsync();
        Check(vm.CurrentPage == 2, "필터 초기화 테스트 준비: 두 번째 페이지 이동 실패");
        vm.SearchText = "page-item-504";
        await WaitUntilAsync(() => vm.Items.Count == 1 && vm.CurrentPage == 1 && vm.TotalMatches == 1);
        Check(!vm.HasPagination && vm.PageText == "1 / 1 페이지" &&
              !vm.PreviousPageCommand.CanExecute(null) && !vm.NextPageCommand.CanExecute(null) &&
              vm.Items[0].DisplayName == "page-item-504.txt",
            "검색 조건 변경이 페이지를 첫 페이지로 초기화하지 않았습니다.");
        vm.SearchText = string.Empty;
        await WaitUntilAsync(() => vm.Items.Count == MainViewModel.ResultsPageSize &&
                                   vm.CurrentPage == 1 && vm.TotalMatches == 505);
        Check(vm.HasPagination && vm.PageText == "1 / 2 페이지" &&
              vm.Items[0].DisplayName == "page-item-504.txt",
            "검색어 초기화 후 첫 페이지가 복원되지 않았습니다.");

        vm.FolderGroupingEnabled = true;
        Check(vm.ResultsView.Groups is not null,
            "페이지 결과의 폴더 그룹 보기가 구성되지 않았습니다.");
        var groupItemCount = vm.ResultsView.Groups!.Cast<System.Windows.Data.CollectionViewGroup>()
            .Sum(group => group.ItemCount);
        Check(groupItemCount == MainViewModel.ResultsPageSize,
            "페이지 결과 그룹 보기의 항목 합계가 페이지 크기와 다릅니다.");
        vm.FolderGroupingEnabled = false;

        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            Check(vm.PageText == "Page 1 of 2", "영어 페이지 표시가 번역되지 않았습니다.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("ko");
        }
        Check(vm.PageText == "1 / 2 페이지", "한국어 페이지 표시가 복원되지 않았습니다.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("페이지 화면 모델 갱신 시간 초과");
            }
            await Task.Delay(20);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
