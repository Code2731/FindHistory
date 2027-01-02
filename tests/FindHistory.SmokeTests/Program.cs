using FindHistory.Models;
using FindHistory.Services;
using FindHistory.Localization;
using FindHistory.ViewModels;
using FindHistory.JumpList;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using System.Text;
using System.Text.Json;

var testRoot = Path.Combine(Path.GetTempPath(), $"FindHistory-Smoke-{Guid.NewGuid():N}");
Directory.CreateDirectory(testRoot);

try
{
    var commandRuns = 0;
    var commandErrors = new List<Exception>();
    var commandCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var commandChanges = 0;
    var asyncCommand = new AsyncCommand(async () =>
    {
        commandRuns++;
        await commandCompletion.Task;
    }, commandErrors.Add);
    asyncCommand.CanExecuteChanged += (_, _) => commandChanges++;
    var runningCommand = asyncCommand.ExecuteAsync();
    Assert(!asyncCommand.CanExecute(null), "실행 중인 명령을 다시 실행할 수 있습니다.");
    await asyncCommand.ExecuteAsync();
    asyncCommand.Execute(null);
    Assert(commandRuns == 1, "실행 중 중복 명령을 차단하지 않았습니다.");
    commandCompletion.SetResult();
    await runningCommand;
    Assert(asyncCommand.CanExecute(null) && commandChanges == 2 && commandErrors.Count == 0,
        "명령 성공 후 실행 상태와 알림이 복구되지 않았습니다.");
    await asyncCommand.ExecuteAsync();
    Assert(commandRuns == 2, "완료된 명령을 다시 실행하지 못했습니다.");

    var failure = new InvalidOperationException("command failure");
    var failingCommand = new AsyncCommand(() => throw failure, commandErrors.Add);
    failingCommand.Execute(null);
    Assert(commandErrors.Count == 1 && ReferenceEquals(commandErrors[0], failure) && failingCommand.CanExecute(null),
        "UI 명령 예외가 오류 처리에 전달되지 않았거나 실행 상태가 복구되지 않았습니다.");
    await AssertThrowsAsync(() => failingCommand.ExecuteAsync(),
        "Task 기반 명령 호출이 예외를 호출자에게 전달하지 않았습니다.");
    Assert(commandErrors.Count == 1 && failingCommand.CanExecute(null),
        "Task 기반 명령 실패가 중복 보고되거나 실행 상태를 유지했습니다.");

    var delayedCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var errorReported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    var delayedCommand = new AsyncCommand(() => delayedCompletion.Task, ex => errorReported.SetResult(ex));
    delayedCommand.Execute(null);
    delayedCompletion.SetException(failure);
    Assert(ReferenceEquals(await errorReported.Task.WaitAsync(TimeSpan.FromSeconds(5)), failure) &&
           delayedCommand.CanExecute(null), "비동기 UI 명령 실패가 보고되지 않았습니다.");

    using (var commandCancellation = new CancellationTokenSource())
    {
        commandCancellation.Cancel();
        var cancelledCommand = new AsyncCommand(() => Task.FromCanceled(commandCancellation.Token), commandErrors.Add);
        cancelledCommand.Execute(null);
        Assert(commandErrors.Count == 1 && cancelledCommand.CanExecute(null),
            "요청된 명령 취소를 오류로 보고하거나 실행 상태를 유지했습니다.");
    }
    var unexpectedCancellation = new OperationCanceledException("not requested");
    new AsyncCommand(() => throw unexpectedCancellation, commandErrors.Add).Execute(null);
    Assert(commandErrors.Count == 2 && ReferenceEquals(commandErrors[1], unexpectedCancellation),
        "취소 요청이 없는 예외를 조용히 무시했습니다.");
    var disabledRuns = 0;
    var disabledCommand = new AsyncCommand(() => { disabledRuns++; return Task.CompletedTask; },
        commandErrors.Add, () => false);
    await disabledCommand.ExecuteAsync();
    disabledCommand.Execute(null);
    Assert(disabledRuns == 0, "비활성 명령이 실행되었습니다.");

    var logDirectory = Path.Combine(testRoot, "logs");
    Directory.CreateDirectory(logDirectory);
    var expiredLog = Path.Combine(logDirectory, "findhistory-2000-01-01.log");
    await File.WriteAllTextAsync(expiredLog, "expired");
    File.SetLastWriteTimeUtc(expiredLog, DateTime.UtcNow.AddDays(-30));
    var logger = new AppLogService(logDirectory, retentionDays: 7, maximumFileBytes: 256);
    for (var index = 0; index < 8; index++)
    {
        logger.Information($"rotation-test-{index}: {new string('x', 120)}");
    }
    var currentLogs = Directory.GetFiles(logDirectory, "findhistory-*.log");
    Assert(!File.Exists(expiredLog), "보관 기간이 지난 로그 파일을 정리하지 못했습니다.");
    Assert(currentLogs.Length >= 2, "로그 파일 크기 제한에 따른 회전이 동작하지 않습니다.");
    Assert(currentLogs.Any(path => File.ReadAllText(path).Contains("rotation-test-7")),
        "회전된 로그에 최신 메시지가 기록되지 않았습니다.");

    var originalPath = Path.Combine(testRoot, "original", "findhistory.db");
    using var database = new RecentDatabase(originalPath);
    await database.InitializeAsync();
    await database.UpsertAsync(new RecentItemCandidate(
        Path.Combine(testRoot, "sample.txt"),
        "sample.txt",
        "TXT",
        "파일",
        Path.Combine(testRoot, "sample.lnk"),
        DateTimeOffset.UtcNow,
        false));

    var originalStats = await database.GetStatsAsync();
    Assert(originalStats.UniqueItems == 1, "첫 항목이 저장되지 않았습니다.");
    Assert((await database.SearchAsync("mple", null)).Count == 1,
        "FTS 부분 문자열 검색이 동작하지 않습니다.");
    Assert((await database.SearchAsync("sa", null)).Count == 1,
        "3자 미만 LIKE 검색이 동작하지 않습니다.");
    Assert((await database.SearchAsync("sample TXT", null)).Count == 1,
        "여러 검색어 AND 검색이 동작하지 않습니다.");
    var initialSourceItem = (await database.SearchAsync("sample.txt", null)).Single();
    Assert(initialSourceItem.Source == CollectionSource.Recent &&
           initialSourceItem.Confidence == RecordConfidence.Exact,
        "최근 항목 감시 기록의 수집원·신뢰도 기본값이 잘못되었습니다.");

    var structuredQuery = SearchQueryParser.Parse(
        "report ext:pdf,*.txt app:\"Other App\" source:jumplist exists:false");
    Assert(structuredQuery.TextTokens.SequenceEqual(["report"]) &&
           structuredQuery.Extensions.SequenceEqual(["PDF", "TXT"]) &&
           structuredQuery.Applications.SequenceEqual(["Other App"]) &&
           structuredQuery.Sources.SequenceEqual([CollectionSource.JumpList]) &&
           structuredQuery.Exists == false,
        "구조화 검색식의 확장자·앱·수집원·존재 조건을 해석하지 못했습니다.");
    var openSaveQuery = SearchQueryParser.Parse("source:opensave");
    Assert(openSaveQuery.Sources.SequenceEqual([CollectionSource.OpenSave]) &&
           openSaveQuery.TextTokens.Count == 0,
        "source:opensave 구조화 검색식을 해석하지 못했습니다.");
    var lastVisitedQuery = SearchQueryParser.Parse("source:lastvisited");
    Assert(lastVisitedQuery.Sources.SequenceEqual([CollectionSource.LastVisited]) &&
           lastVisitedQuery.TextTokens.Count == 0,
        "source:lastvisited 구조화 검색식을 해석하지 못했습니다.");
    var editorQuery = SearchQueryParser.Parse("source:editor");
    Assert(editorQuery.Sources.SequenceEqual([CollectionSource.Editor]) &&
           editorQuery.TextTokens.Count == 0,
        "source:editor 구조화 검색식을 해석하지 못했습니다.");
    var uriQuery = SearchQueryParser.Parse("source:uri");
    Assert(uriQuery.Sources.SequenceEqual([CollectionSource.Uri]) &&
           uriQuery.TextTokens.Count == 0,
        "source:uri 구조화 검색식을 해석하지 못했습니다.");
    var pathQuery = SearchQueryParser.Parse(@"D:\Work https://example.com source:unknown");
    Assert(pathQuery.TextTokens.SequenceEqual([@"D:\Work", "https://example.com", "source:unknown"]) &&
           pathQuery.Extensions.Count == 0 && pathQuery.Applications.Count == 0 &&
           pathQuery.Sources.Count == 0 && pathQuery.Exists is null,
        "경로·URL 또는 알 수 없는 구조화 접두사를 일반 검색어로 유지하지 못했습니다.");
    var dateQuery = SearchQueryParser.Parse("after:2026-09-01 before:2026.09.03");
    Assert(dateQuery.TextTokens.Count == 0 &&
           dateQuery.AfterDate == new DateOnly(2026, 9, 1) &&
           dateQuery.BeforeDate == new DateOnly(2026, 9, 3),
        "구조화 날짜 검색식을 해석하지 못했습니다.");
    var invalidDateQuery = SearchQueryParser.Parse("after:not-a-date");
    Assert(invalidDateQuery.TextTokens.SequenceEqual(["after:not-a-date"]) &&
           invalidDateQuery.AfterDate is null,
        "잘못된 날짜 토큰을 일반 검색어로 유지하지 못했습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        Path.Combine(testRoot, "wildcard_aXb.txt"),
        "wildcard_aXb.txt",
        "TXT",
        "파일",
        Path.Combine(testRoot, "wildcard.lnk"),
        DateTimeOffset.UtcNow,
        false));
    Assert((await database.SearchAsync("_b", null)).Count == 0,
        "LIKE 와일드카드 문자가 이스케이프되지 않았습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        Path.Combine(testRoot, "videos", "clip_2026.mp4"),
        "clip_2026.mp4",
        "MP4",
        "파일",
        Path.Combine(testRoot, "video.lnk"),
        DateTimeOffset.UtcNow,
        false));
    Assert((await database.SearchAsync("*.mp4", null)).Count == 1,
        "별표 확장자 와일드카드 검색이 동작하지 않습니다.");
    Assert((await database.SearchAsync("*.MP4", null)).Count == 1,
        "확장자 와일드카드 검색이 대소문자를 구분하고 있습니다.");
    Assert((await database.SearchAsync("clip_20??.mp4", null)).Count == 1,
        "물음표 한 글자 와일드카드 검색이 동작하지 않습니다.");
    Assert((await database.SearchAsync("*.avi", null)).Count == 0,
        "와일드카드 확장자 검색이 다른 확장자를 반환했습니다.");

    var sourceTarget = Path.Combine(testRoot, "sources", "jumplist-only.txt");
    var sourceTime = new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    await database.UpsertAsync(new RecentItemCandidate(
        sourceTarget, "jumplist-only.txt", "TXT", "파일", "jumplist.lnk", sourceTime, true,
        CollectionSource.JumpList, RecordConfidence.Estimated));
    var estimatedSourceItem = (await database.SearchAsync("jumplist-only", null)).Single();
    Assert(estimatedSourceItem.Source == CollectionSource.JumpList &&
           estimatedSourceItem.Confidence == RecordConfidence.Estimated &&
           estimatedSourceItem.SourceSummaryText.Contains("추정", StringComparison.Ordinal),
        "Jump List 추정 기록의 수집원·신뢰도가 저장되지 않았습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        sourceTarget, "jumplist-only.txt", "TXT", "파일", "recentdocs.lnk", sourceTime.AddMinutes(1), true,
        CollectionSource.RecentDocs, RecordConfidence.Exact));
    var upgradedSourceItem = (await database.SearchAsync("jumplist-only", null)).Single();
    Assert(upgradedSourceItem.Source == CollectionSource.RecentDocs &&
           upgradedSourceItem.Confidence == RecordConfidence.Exact,
        "정확한 최근 문서 관측이 추정 Jump List 기록을 승격하지 못했습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        sourceTarget, "jumplist-only.txt", "TXT", "파일", "jumplist.lnk", sourceTime.AddMinutes(2), true,
        CollectionSource.JumpList, RecordConfidence.Estimated));
    var notDowngradedItem = (await database.SearchAsync("jumplist-only", null)).Single();
    Assert(notDowngradedItem.Source == CollectionSource.RecentDocs &&
           notDowngradedItem.Confidence == RecordConfidence.Exact &&
           !notDowngradedItem.SourceSummaryText.Contains("추정", StringComparison.Ordinal),
        "약한 수집원·추정 기록이 이미 정확한 항목을 덮어썼습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        sourceTarget, "jumplist-only.txt", "TXT", "파일", "jumplist-only.lnk", sourceTime.AddMinutes(3), true,
        CollectionSource.Recent, RecordConfidence.Exact));
    var authoritativeSourceItem = (await database.SearchAsync("jumplist-only", null)).Single();
    Assert(authoritativeSourceItem.Source == CollectionSource.Recent &&
           authoritativeSourceItem.Confidence == RecordConfidence.Exact,
        "실시간 최근 항목 수집원이 최우선으로 적용되지 않았습니다.");

    var appTaggedTarget = Path.Combine(testRoot, "sources", "app-tagged.txt");
    await database.UpsertAsync(new RecentItemCandidate(
        appTaggedTarget, "app-tagged.txt", "TXT", "파일", "app-tagged.lnk", sourceTime.AddMinutes(4), true,
        CollectionSource.JumpList, RecordConfidence.Estimated,
        "0123456789abcdef", "Sample App", "catalog"));
    var appTaggedItem = (await database.SearchAsync("app-tagged", null)).Single();
    Assert(appTaggedItem.AppId == "0123456789abcdef" &&
           appTaggedItem.ApplicationName == "Sample App" &&
           appTaggedItem.ApplicationSource == "catalog" &&
           appTaggedItem.ApplicationText == "Sample App" &&
           appTaggedItem.ApplicationToolTip.Contains("내장 카탈로그", StringComparison.Ordinal),
        "애플리케이션 식별 정보가 항목에 저장되지 않았습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        appTaggedTarget, "app-tagged.txt", "TXT", "파일", "app-tagged.lnk", sourceTime.AddMinutes(5), true,
        CollectionSource.Recent, RecordConfidence.Exact));
    var preservedAppItem = (await database.SearchAsync("app-tagged", null)).Single();
    Assert(preservedAppItem.ApplicationName == "Sample App" &&
           preservedAppItem.AppId == "0123456789abcdef" &&
           preservedAppItem.Confidence == RecordConfidence.Exact,
        "애플리케이션 정보가 없는 정확한 관측이 기존 앱 식별 정보를 지웠습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        appTaggedTarget, "app-tagged.txt", "TXT", "파일", "app-tagged.lnk", sourceTime.AddMinutes(6), true,
        CollectionSource.JumpList, RecordConfidence.Estimated,
        "fedcba9876543210", "Other App", "catalog"));
    var updatedAppItem = (await database.SearchAsync("app-tagged", null)).Single();
    Assert(updatedAppItem.AppId == "fedcba9876543210" &&
           updatedAppItem.ApplicationName == "Other App" &&
           updatedAppItem.Source == CollectionSource.Recent &&
           updatedAppItem.Confidence == RecordConfidence.Exact,
        "더 최신 Jump List 관측의 애플리케이션 정보가 반영되지 않았습니다.");

    var aggregationTarget = Path.Combine(testRoot, "sources", "aggregation.txt");
    var aggregationFirst = new DateTimeOffset(2026, 9, 4, 10, 0, 0, TimeSpan.Zero);
    var aggregationSecond = aggregationFirst.AddHours(1);
    await database.UpsertAsync(new RecentItemCandidate(
        aggregationTarget, "aggregation.txt", "TXT", "파일", "aggregation.lnk", aggregationFirst, true,
        CollectionSource.Recent, RecordConfidence.Exact,
        "1111111111111111", "First App", "catalog"));
    await database.UpsertAsync(new RecentItemCandidate(
        aggregationTarget, "aggregation.txt", "TXT", "파일", "aggregation.lnk", aggregationFirst, true,
        CollectionSource.Recent, RecordConfidence.Exact,
        "1111111111111111", "First App", "catalog"));
    var deduplicatedCounts = await ReadSourceCountsAsync(database.DatabasePath, aggregationTarget);
    Assert(deduplicatedCounts.SequenceEqual([1L, 1L, 0L, 1L]),
        "같은 정확 이벤트 시각을 다시 저장했을 때 수집원 횟수가 증가했습니다.");

    await database.UpsertAsync(new RecentItemCandidate(
        aggregationTarget, "aggregation.txt", "TXT", "파일", "aggregation.lnk", aggregationSecond, true,
        CollectionSource.Recent, RecordConfidence.Exact,
        "2222222222222222", "Second App", "catalog"));
    var exactCounts = await ReadSourceCountsAsync(database.DatabasePath, aggregationTarget);
    Assert(exactCounts.SequenceEqual([2L, 2L, 0L, 1L]),
        "새 정확 이벤트 시각이 수집원 정확 횟수에 반영되지 않았습니다.");

    var aggregationJumpTime = aggregationFirst.AddHours(-1);
    await database.UpsertAsync(new RecentItemCandidate(
        aggregationTarget, "aggregation.txt", "TXT", "파일", "aggregation-jump.lnk",
        aggregationJumpTime, true, CollectionSource.JumpList, RecordConfidence.Estimated,
        "3333333333333333", "Jump App", "catalog"));
    await database.UpsertAsync(new RecentItemCandidate(
        aggregationTarget, "aggregation.txt", "TXT", "파일", "aggregation-jump.lnk",
        aggregationJumpTime, true, CollectionSource.JumpList, RecordConfidence.Estimated,
        "3333333333333333", "Jump App", "catalog"));
    var aggregatedItem = (await database.SearchAsync("aggregation", null)).Single();
    var aggregatedRows = await ReadAllSourceRowsAsync(database.DatabasePath, aggregationTarget);
    var aggregatedSnapshotItem = (await database.SearchWithStatsAsync("aggregation", null))
        .Items.Single();
    Assert(aggregatedItem.Sources is null &&
           aggregatedSnapshotItem.Sources is { Count: 2 } &&
           aggregatedSnapshotItem.Sources.SequenceEqual([CollectionSource.Recent, CollectionSource.JumpList]),
        "일반 검색은 수집원 목록을 추가 조회하지 않거나 UI 스냅샷이 수집원 행을 읽지 못했습니다.");
    Assert(aggregatedItem.OpenCount == 3 &&
           aggregatedItem.ApplicationName == "Second App" &&
           aggregatedRows.Length == 2 &&
           aggregatedRows.Single(row => row.Source == "recent") is
               { OpenCount: 2, Exact: 2, Estimated: 0, Confidence: "exact", AppName: "Second App" } &&
           aggregatedRows.Single(row => row.Source == "jumplist") is
               { OpenCount: 1, Exact: 0, Estimated: 1, Confidence: "estimated", AppName: "Jump App" },
        "정확/추정 수집원 집계, 동일 시각 중복 제거, 수집원별 앱 정보가 올바르지 않습니다.");

    var promotionTarget = Path.Combine(testRoot, "sources", "promotion.txt");
    var promotionTime = new DateTimeOffset(2026, 9, 5, 8, 0, 0, TimeSpan.Zero);
    await database.UpsertAsync(new RecentItemCandidate(
        promotionTarget, "promotion.txt", "TXT", "파일", "promotion-jump.lnk", promotionTime, true,
        CollectionSource.JumpList, RecordConfidence.Estimated,
        "4444444444444444", "Before Promotion", "catalog"));
    await database.UpsertAsync(new RecentItemCandidate(
        promotionTarget, "promotion.txt", "TXT", "파일", "promotion.lnk", promotionTime, true,
        CollectionSource.Recent, RecordConfidence.Exact,
        "5555555555555555", "After Promotion", "registry"));
    var promotedItem = (await database.SearchAsync("promotion", null)).Single();
    var promotedRows = await ReadAllSourceRowsAsync(database.DatabasePath, promotionTarget);
    Assert(promotedItem.OpenCount == 1 &&
           promotedItem.Source == CollectionSource.Recent &&
           promotedItem.Confidence == RecordConfidence.Exact &&
           promotedRows.Single(row => row.Source == "recent") is
               { OpenCount: 1, Exact: 1, Estimated: 0, Confidence: "exact", AppName: "After Promotion" } &&
           promotedRows.Single(row => row.Source == "jumplist") is
               { OpenCount: 0, Exact: 0, Estimated: 0, Confidence: "estimated" },
        "추정 이벤트가 같은 시각의 정확 이벤트로 승격될 때 수집원 횟수가 조정되지 않았습니다.");

    await using (var accessDatabase = new RecentDatabase(
                     Path.Combine(testRoot, "access-count", "findhistory.db")))
    {
        await accessDatabase.InitializeAsync();
        var accessTarget = Path.Combine(testRoot, "access-count", "access-count.txt");
        var accessTime = new DateTimeOffset(2026, 9, 6, 10, 0, 0, TimeSpan.Zero);
        await accessDatabase.UpsertAsync(new RecentItemCandidate(
            accessTarget, "access-count.txt", "TXT", "파일", "access-count.lnk", accessTime, true,
            CollectionSource.JumpList, RecordConfidence.Estimated,
            EstimatedAccessCount: 5));
        var accessItem = (await accessDatabase.SearchAsync("access-count", null)).Single();
        var accessRows = await ReadAllSourceRowsAsync(accessDatabase.DatabasePath, accessTarget);
        Assert(accessItem.OpenCount == 5 &&
               accessRows.Single(row => row.Source == "jumplist") is
                   { OpenCount: 5, Exact: 0, Estimated: 5, Confidence: "estimated" },
            "DestList 접근 횟수가 새 Jump List 수집원 추정 횟수에 반영되지 않았습니다.");
        await accessDatabase.UpsertAsync(new RecentItemCandidate(
            accessTarget, "access-count.txt", "TXT", "파일", "access-count.lnk", accessTime, true,
            CollectionSource.JumpList, RecordConfidence.Estimated,
            EstimatedAccessCount: 7));
        accessRows = await ReadAllSourceRowsAsync(accessDatabase.DatabasePath, accessTarget);
        Assert(accessRows.Single(row => row.Source == "jumplist") is
                   { OpenCount: 7, Estimated: 7 },
            "같은 시각의 더 큰 DestList 접근 횟수가 최대값으로 반영되지 않았습니다.");
        await accessDatabase.UpsertAsync(new RecentItemCandidate(
            accessTarget, "access-count.txt", "TXT", "파일", "access-count.lnk",
            accessTime.AddHours(1), true, CollectionSource.JumpList, RecordConfidence.Estimated,
            EstimatedAccessCount: 3));
        accessItem = (await accessDatabase.SearchAsync("access-count", null)).Single();
        accessRows = await ReadAllSourceRowsAsync(accessDatabase.DatabasePath, accessTarget);
        Assert(accessItem.OpenCount == 7 &&
               accessRows.Single(row => row.Source == "jumplist") is
                   { OpenCount: 7, Estimated: 7 },
            "더 작은 DestList 접근 횟수가 기존 최대 추정 횟수를 감소시켰습니다.");
    }

    var estimatedExportTarget = Path.Combine(testRoot, "sources", "estimated-jump.txt");
    await database.UpsertAsync(new RecentItemCandidate(
        estimatedExportTarget, "estimated-jump.txt", "TXT", "파일", "estimated-jump.lnk",
        new DateTimeOffset(2026, 9, 2, 12, 0, 0, TimeSpan.Zero), true,
        CollectionSource.JumpList, RecordConfidence.Estimated,
        "abcdef0123456789", "Estimated App", "catalog"));

    var jumpListFiltered = await database.SearchWithStatsAsync("", null,
        filters: new HistoryFilters(CollectionSource: CollectionSource.JumpList));
    Assert(jumpListFiltered.Items.Count == 5 &&
           jumpListFiltered.Items.Any(item => item.DisplayName == "estimated-jump.txt") &&
           jumpListFiltered.Items.Any(item => item.DisplayName == "aggregation.txt") &&
           jumpListFiltered.Items.Any(item => item.DisplayName == "promotion.txt"),
        "수집원 필터가 Jump List 수집원 행이 있는 항목을 모두 반환하지 않았습니다.");
    var combinedSourceItem = jumpListFiltered.Items.Single(item => item.DisplayName == "jumplist-only.txt");
    Assert(combinedSourceItem.Sources is { Count: 3 } &&
           combinedSourceItem.Sources.Contains(CollectionSource.Recent) &&
           combinedSourceItem.Sources.Contains(CollectionSource.RecentDocs) &&
           combinedSourceItem.Sources.Contains(CollectionSource.JumpList) &&
           combinedSourceItem.SourceSummaryText.Contains("+2", StringComparison.Ordinal) &&
           combinedSourceItem.SourceToolTipText.Contains("Jump List", StringComparison.Ordinal) &&
           combinedSourceItem.SourceToolTipText.Contains("최근 문서", StringComparison.Ordinal),
        "다중 수집원 항목의 대표 출처·전체 출처·툴팁이 올바르지 않습니다.");
    var combinedSourceDetails = await database.GetItemSourceDetailsAsync(combinedSourceItem.Id);
    Assert(combinedSourceDetails.Count == 3 &&
           combinedSourceDetails.Select(detail => detail.Source)
               .SequenceEqual([CollectionSource.Recent, CollectionSource.RecentDocs, CollectionSource.JumpList]) &&
           combinedSourceDetails.Single(detail => detail.Source == CollectionSource.Recent) is
               { OpenCount: 1, ExactOpenCount: 1, EstimatedOpenCount: 0,
                 Confidence: RecordConfidence.Exact } &&
           combinedSourceDetails.Single(detail => detail.Source == CollectionSource.RecentDocs) is
               { OpenCount: 1, ExactOpenCount: 1, EstimatedOpenCount: 0,
                 Confidence: RecordConfidence.Exact } &&
           combinedSourceDetails.Single(detail => detail.Source == CollectionSource.JumpList) is
               { OpenCount: 1, ExactOpenCount: 0, EstimatedOpenCount: 1,
                 Confidence: RecordConfidence.Estimated } &&
           combinedSourceDetails.All(detail => detail.FirstSeen <= detail.LastSeen &&
                                                detail.SourceLinkPath.Length > 0),
        "수집원별 상세 정보가 항목의 집계와 일치하지 않습니다.");
    var recentFiltered = await database.SearchWithStatsAsync("", null,
        filters: new HistoryFilters(CollectionSource: CollectionSource.Recent));
    Assert(recentFiltered.Items.Count == 7 &&
           recentFiltered.Items.All(item => item.Source == CollectionSource.Recent),
        "수집원 필터가 최근 항목만 반환하지 않았습니다.");

    var appNames = await database.GetApplicationNamesAsync();
    Assert(appNames.Contains("Other App", StringComparer.Ordinal) &&
           appNames.Contains("Estimated App", StringComparer.Ordinal) &&
           !appNames.Contains(string.Empty),
        "애플리케이션 이름 목록에 빈 값이나 누락된 앱이 있습니다.");
    var appFiltered = await database.SearchWithStatsAsync("", null,
        filters: new HistoryFilters(ApplicationName: "Other App"));
    Assert(appFiltered.Items.Count == 1 &&
           appFiltered.Items[0].DisplayName == "app-tagged.txt",
        "애플리케이션 필터가 지정한 앱의 항목만 반환하지 않았습니다.");
    var applicationDiagnostics = await database.GetApplicationDiagnosticsAsync();
    Assert(applicationDiagnostics.Count >= 2 &&
           applicationDiagnostics.Any(diagnostic =>
               diagnostic.ApplicationName == "Other App" &&
               diagnostic.ItemCount == 1) &&
           applicationDiagnostics.Any(diagnostic =>
               diagnostic.ApplicationName == "Estimated App" &&
               diagnostic.ItemCount == 1 &&
               diagnostic.ExactItems + diagnostic.EstimatedItems == diagnostic.ItemCount),
        "애플리케이션별 진단 통계가 항목·정확/추정 합계와 일치하지 않습니다.");
    Assert((await database.SearchAsync("Other App", null)).Count == 1,
        "애플리케이션 이름이 FTS 검색에 포함되지 않았습니다.");
    Assert((await database.SearchAsync("Estimated App", null)).Count == 1,
        "다른 애플리케이션 이름이 FTS 검색에서 누락되었습니다.");
    Assert((await database.SearchAsync("app:\"Other App\"", null)).Count == 1,
        "구조화 앱 검색식이 동작하지 않았습니다.");
    Assert((await database.SearchAsync("ext:txt app:\"Estimated App\"", null)).Count == 1,
        "구조화 확장자·앱 검색식이 동작하지 않았습니다.");
    Assert((await database.SearchAsync("source:jumplist ext:txt", null)).Count == 5,
        "구조화 수집원·확장자 검색식이 동작하지 않았습니다.");
    Assert((await database.SearchAsync("source:recentdocs ext:txt", null)).Count == 1,
        "구조화 최근 문서 수집원 검색식이 동작하지 않았습니다.");
    Assert((await database.SearchAsync("exists:false ext:mp4", null)).Count == 1,
        "구조화 존재 상태 검색식이 동작하지 않았습니다.");
    Assert((await database.SearchAsync("after:2026-12-01", null)).Count == 3,
        "구조화 after 날짜 검색식이 동작하지 않았습니다.");
    Assert((await database.SearchAsync("before:2026-09-02", null)).Count == 2,
        "구조화 before 날짜 검색식이 동작하지 않았습니다.");
    Assert((await database.SearchAsync("after:2026-09-01 before:2026-09-02 ext:txt", null)).Count == 2,
        "구조화 날짜·확장자 조합 검색식이 동작하지 않았습니다.");
    var noApplicationFiltered = await database.SearchWithStatsAsync("", null,
        filters: new HistoryFilters(NoApplication: true));
    Assert(noApplicationFiltered.Items.Count > 0 &&
           noApplicationFiltered.Items.All(item => string.IsNullOrWhiteSpace(item.ApplicationName)) &&
           noApplicationFiltered.Items.Any(item => item.DisplayName == "sample.txt") &&
           noApplicationFiltered.Items.All(item => item.DisplayName != "app-tagged.txt"),
        "앱 없음 필터가 앱 이름이 없는 항목만 반환하지 않았습니다.");

    Assert((await database.SearchAsync(string.Empty, DateTimeOffset.UtcNow.AddDays(1))).Count == 0,
        "미래 기간 필터가 결과를 반환했습니다.");

    var snapshot = await database.SearchWithStatsAsync("sample", null);
    Assert(snapshot.Items.Count == 1 && snapshot.Stats.UniqueItems == 8,
        "검색 결과와 통계를 한 번에 읽지 못했습니다.");

    var batch = Enumerable.Range(0, 25)
        .Select(index => new RecentItemCandidate(
            Path.Combine(testRoot, "batch", $"batch_{index:D3}.dat"),
            $"batch_{index:D3}.dat",
            "DAT",
            "파일",
            Path.Combine(testRoot, "batch-links", $"batch_{index:D3}.lnk"),
            DateTimeOffset.UtcNow.AddMilliseconds(index),
            false))
        .ToArray();
    await database.UpsertManyAsync(batch);
    Assert((await database.SearchAsync("batch_012", null)).Count == 1,
        "배치 저장 항목을 FTS에서 찾지 못했습니다.");

    var stableTarget = Path.Combine(testRoot, "stable-target.bin");
    await database.UpsertAsync(new RecentItemCandidate(stableTarget, "initial_label.bin", "BIN", "파일",
        Path.Combine(testRoot, "stable.lnk"), DateTimeOffset.UtcNow, false));
    await database.UpsertAsync(new RecentItemCandidate(stableTarget, "updated_label.bin", "BIN", "파일",
        Path.Combine(testRoot, "stable.lnk"), DateTimeOffset.UtcNow.AddSeconds(1), false));
    Assert((await database.SearchAsync("updated_label", null)).Count == 1,
        "수정된 항목이 FTS 인덱스에 반영되지 않았습니다.");
    var updatedStats = await database.GetStatsAsync();
    Assert(updatedStats.UniqueItems == 34 && updatedStats.TotalOpenCount == 40,
        "누적 통계 트리거가 추가/갱신 횟수를 정확히 반영하지 못했습니다.");

    var eventTarget = Path.Combine(testRoot, "timeline", "daily-notes.md");
    var firstDay = new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.Zero);
    var secondDayMorning = new DateTimeOffset(2026, 9, 21, 9, 0, 0, TimeSpan.Zero);
    var secondDayEvening = new DateTimeOffset(2026, 9, 21, 18, 30, 0, TimeSpan.Zero);
    foreach (var openedAt in new[] { firstDay, secondDayMorning, secondDayEvening, secondDayEvening })
    {
        await database.UpsertAsync(new RecentItemCandidate(
            eventTarget,
            "daily-notes.md",
            "MD",
            "파일",
            Path.Combine(testRoot, "daily-notes.lnk"),
            openedAt,
            false));
    }

    var secondDayRange = new HistoryDateRange(
        new DateTimeOffset(2026, 9, 21, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 9, 22, 0, 0, 0, TimeSpan.Zero),
        "2026-09-21");
    var secondDaySnapshot = await database.SearchWithStatsAsync("daily-notes", secondDayRange);
    Assert(secondDaySnapshot.Items.Count == 1,
        "특정 날짜에 연 파일을 찾지 못했습니다.");
    Assert(secondDaySnapshot.Items[0].OpenCount == 2,
        "같은 날짜의 중복 감시 이벤트를 제거하거나 열기 횟수를 집계하지 못했습니다.");
    Assert(secondDaySnapshot.Items[0].LastSeen == secondDayEvening,
        "특정 날짜 안의 마지막 열기 시각이 정확하지 않습니다.");
    Assert(!secondDaySnapshot.Items[0].IsEstimatedHistory,
        "새로 수집한 날짜 기록이 추정 기록으로 표시되었습니다.");

    var activityRange = new HistoryDateRange(
        new DateTimeOffset(2026, 9, 20, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 9, 23, 0, 0, 0, TimeSpan.Zero),
        "활동 집계 테스트");
    var dailyActivity = await database.GetDailyActivityAsync(activityRange, TimeZoneInfo.Utc);
    Assert(dailyActivity.Count == 2,
        "열기 이벤트가 있는 날짜만 활동 집계에 포함되지 않았습니다.");
    Assert(dailyActivity.Single(day => day.Date == new DateTime(2026, 9, 20)).OpenCount == 1,
        "첫 번째 날짜의 활동 횟수가 정확하지 않습니다.");
    Assert(dailyActivity.Single(day => day.Date == new DateTime(2026, 9, 21)).OpenCount == 2,
        "중복 이벤트 제거 후 두 번째 날짜의 활동 횟수가 정확하지 않습니다.");
    Assert(dailyActivity.All(day => !day.ContainsEstimated),
        "새로 수집한 활동이 추정 기록으로 잘못 표시되었습니다.");
    Assert(ActivityLevelCalculator.Calculate(0, 0) == 0,
        "활동이 없는 날짜에 히트맵 단계가 표시되었습니다.");
    Assert(ActivityLevelCalculator.Calculate(1, 1) == 1,
        "기록이 한 건뿐일 때 최대 활동 색상으로 표시되었습니다.");
    Assert(ActivityLevelCalculator.Calculate(3, 3) == 1 &&
           ActivityLevelCalculator.Calculate(4, 4) == 2 &&
           ActivityLevelCalculator.Calculate(10, 10) == 3 &&
           ActivityLevelCalculator.Calculate(25, 25) == 4,
        "히트맵 절대 활동 임계값이 올바르게 적용되지 않았습니다.");
    Assert(ActivityLevelCalculator.Calculate(2, 100) == 1 &&
           ActivityLevelCalculator.Calculate(100, 1000) == 3,
        "절대 임계값과 기간 내 상대 비교가 함께 적용되지 않았습니다.");

    var emptyDayRange = new HistoryDateRange(
        new DateTimeOffset(2026, 9, 22, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 9, 23, 0, 0, 0, TimeSpan.Zero),
        "2026-09-22");
    Assert((await database.SearchWithStatsAsync("daily-notes", emptyDayRange)).Items.Count == 0,
        "열지 않은 날짜에 파일이 반환되었습니다.");

    var boundaryTarget = Path.Combine(testRoot, "timeline", "boundary.txt");
    var boundaryStart = new DateTimeOffset(2026, 9, 25, 0, 0, 0, TimeSpan.Zero);
    var boundaryEnd = boundaryStart.AddDays(1);
    foreach (var openedAt in new[]
             {
                 boundaryStart,
                 boundaryStart,
                 boundaryEnd.AddTicks(-1),
                 boundaryEnd
             })
    {
        await database.UpsertAsync(new RecentItemCandidate(
            boundaryTarget,
            "boundary.txt",
            "TXT",
            "파일",
            Path.Combine(testRoot, "boundary.lnk"),
            openedAt,
            false));
    }

    var boundaryRange = new HistoryDateRange(boundaryStart, boundaryEnd, "경계 테스트");
    var boundarySnapshot = await database.SearchWithStatsAsync("boundary", boundaryRange);
    Assert(boundarySnapshot.Items.Count == 1 && boundarySnapshot.Items[0].OpenCount == 2,
        "날짜 범위가 시작 시각 포함·종료 시각 제외 또는 중복 이벤트 제거 규칙을 지키지 않았습니다.");
    Assert(boundarySnapshot.Items[0].LastSeen == boundaryEnd.AddTicks(-1),
        "날짜 범위 종료 직전 이벤트를 찾지 못했거나 종료 경계 이벤트를 포함했습니다.");

    var filtered = await database.SearchWithStatsAsync("boundary", boundaryRange,
        filters: new HistoryFilters("*.txt", false, Path.Combine(testRoot, "timeline")));
    Assert(filtered.Items.Count == 1 && filtered.Items[0].OpenCount == 2,
        "검색어·날짜·확장자·존재 여부·폴더 AND 필터가 동작하지 않습니다.");
    Assert((await database.SearchWithStatsAsync("boundary", boundaryRange,
        filters: new HistoryFilters("TXT", true))).Items.Count == 0,
        "존재 여부 필터가 다른 상태의 기록을 반환했습니다.");
    Assert((await database.SearchWithStatsAsync("boundary", boundaryRange,
        filters: new HistoryFilters("PDF"))).Items.Count == 0,
        "확장자 필터가 다른 확장자를 반환했습니다.");
    Assert((await database.SearchWithStatsAsync("boundary", boundaryRange,
        filters: new HistoryFilters(Folder: Path.Combine(testRoot, "time")))).Items.Count == 0,
        "폴더 필터가 이름의 일부만 같은 인접 폴더를 반환했습니다.");
    var invalidFolderFilter = new HistoryFilters(Folder: "invalid\0folder");
    await AssertThrowsAsync(
        () => database.SearchWithStatsAsync("boundary", boundaryRange, filters: invalidFolderFilter),
        "잘못된 저장 폴더 경로가 검색 오류로 명확하게 처리되지 않았습니다.");
    var literalFolder = Path.Combine(testRoot, "work_%");
    await database.UpsertAsync(new RecentItemCandidate(Path.Combine(literalFolder, "nested", "literal.txt"),
        "literal.txt", "TXT", "파일", Path.Combine(testRoot, "literal.lnk"), boundaryStart, true));
    await database.UpsertAsync(new RecentItemCandidate(Path.Combine(testRoot, "work_X", "literal.txt"),
        "literal.txt", "TXT", "파일", Path.Combine(testRoot, "other-literal.lnk"), boundaryStart, true));
    Assert((await database.SearchWithStatsAsync("literal", boundaryRange,
        filters: new HistoryFilters(".txt", true, literalFolder))).Items.Count == 1,
        "폴더의 LIKE 특수문자를 리터럴로 처리하거나 하위 폴더를 포함하지 못했습니다.");

    await using (var multiExtensionDatabase = new RecentDatabase(Path.Combine(testRoot, "multi-extension.db")))
    {
        await multiExtensionDatabase.InitializeAsync();
        var multiFolder = Path.Combine(testRoot, "multi-extension");
        RecentItemCandidate MultiItem(string parent, string extension, bool exists, DateTimeOffset openedAt) =>
            new(Path.Combine(parent, "sample." + extension), "sample." + extension, extension,
                "파일", Path.Combine(parent, extension + ".lnk"), openedAt, exists);
        await multiExtensionDatabase.UpsertManyAsync(new[]
        {
            MultiItem(multiFolder, "TXT", true, boundaryStart),
            MultiItem(Path.Combine(multiFolder, "nested"), "pdf", true, boundaryStart),
            MultiItem(multiFolder, "MP4", false, boundaryStart),
            MultiItem(multiFolder, "AVI", true, boundaryEnd),
            MultiItem(Path.Combine(testRoot, "outside"), "TXT", true, boundaryStart)
        });
        var multiFilters = new HistoryFilters("*.txt, .PDF; TXT\t mp4\navi", true, multiFolder);
        var multiResults = await multiExtensionDatabase.SearchWithStatsAsync("sample", boundaryRange,
            filters: multiFilters);
        Assert(multiResults.Items.Count == 2 && multiResults.Items.Select(item => item.Extension)
                .ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(new[] { "TXT", "PDF" }),
            "다중 확장자 OR 조건 또는 날짜·폴더·존재 상태 AND 조건이 동작하지 않습니다.");
        Assert((await multiExtensionDatabase.SearchWithStatsAsync("", null,
            filters: new HistoryFilters("txt,pdf"))).Items.Count == 3,
            "다중 확장자가 모든 일치 항목을 반환하지 않았습니다.");
        Assert((await multiExtensionDatabase.SearchWithStatsAsync("", null,
            filters: new HistoryFilters(", ; \t"))).Items.Count == 5,
            "구분자만 입력한 확장자 필터가 빈 조건으로 처리되지 않았습니다.");
        Assert((await multiExtensionDatabase.SearchWithStatsAsync("", null,
            filters: new HistoryFilters("txt') OR 1=1 --"))).Items.Count == 0,
            "확장자 입력이 SQL 조건으로 실행되었습니다.");
        var multiJson = Path.Combine(testRoot, "multi-extension.json");
        var multiCsv = Path.Combine(testRoot, "multi-extension.csv");
        await multiExtensionDatabase.ExportSearchToAsync(multiJson, "json", "sample", boundaryRange, multiFilters);
        await multiExtensionDatabase.ExportSearchToAsync(multiCsv, "csv", "sample", boundaryRange, multiFilters);
        Assert((await ReadExportItemsAsync(multiJson)).Length == 2 &&
               (await File.ReadAllLinesAsync(multiCsv)).Length == 3,
            "다중 확장자 내보내기 결과가 검색 결과와 다릅니다.");
    }

    var pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
    var springDstRange = HistoryDateRangeFactory.CreateLocalCalendarRange(
        new DateTime(2026, 3, 8), new DateTime(2026, 3, 9), "DST 시작", pacific);
    var fallDstRange = HistoryDateRangeFactory.CreateLocalCalendarRange(
        new DateTime(2026, 11, 1), new DateTime(2026, 11, 2), "DST 종료", pacific);
    Assert(springDstRange.EndUtc - springDstRange.StartUtc == TimeSpan.FromHours(23),
        "DST 시작일의 로컬 날짜 범위를 23시간으로 변환하지 못했습니다.");
    Assert(fallDstRange.EndUtc - fallDstRange.StartUtc == TimeSpan.FromHours(25),
        "DST 종료일의 로컬 날짜 범위를 25시간으로 변환하지 못했습니다.");
    var springDstEvents = new[]
    {
        new DateTimeOffset(2026, 3, 8, 7, 59, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 3, 8, 8, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 3, 8, 9, 30, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 3, 8, 10, 30, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 3, 9, 7, 0, 0, TimeSpan.Zero)
    };
    for (var index = 0; index < springDstEvents.Length; index++)
    {
        await database.UpsertAsync(new RecentItemCandidate(
            Path.Combine(testRoot, "dst", $"spring-{index}.txt"), $"spring-{index}.txt", "TXT", "파일",
            Path.Combine(testRoot, "dst", $"spring-{index}.lnk"), springDstEvents[index], false));
    }
    var springDstActivity = await database.GetDailyActivityAsync(springDstRange, pacific);
    Assert(springDstActivity.Count == 1 &&
           springDstActivity[0].Date == new DateTime(2026, 3, 8) &&
           springDstActivity[0].OpenCount == 3,
        "SQL 활동 집계가 DST 시작일의 로컬 경계 또는 23시간 범위를 정확히 처리하지 못했습니다.");
    var fallDstEvents = new[]
    {
        new DateTimeOffset(2026, 11, 1, 6, 59, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 1, 7, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 1, 8, 30, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 1, 9, 30, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero)
    };
    for (var index = 0; index < fallDstEvents.Length; index++)
    {
        await database.UpsertAsync(new RecentItemCandidate(
            Path.Combine(testRoot, "dst", $"fall-{index}.txt"), $"fall-{index}.txt", "TXT", "파일",
            Path.Combine(testRoot, "dst", $"fall-{index}.lnk"), fallDstEvents[index], false));
    }
    var fallDstActivity = await database.GetDailyActivityAsync(fallDstRange, pacific);
    Assert(fallDstActivity.Count == 1 &&
           fallDstActivity[0].Date == new DateTime(2026, 11, 1) &&
           fallDstActivity[0].OpenCount == 3,
        "SQL 활동 집계가 DST 종료일의 중복 시각 또는 25시간 범위를 정확히 처리하지 못했습니다.");

    var databaseDiagnostics = await database.GetDiagnosticsAsync();
    var extendedActivity = await database.GetDailyActivityAsync(
        new HistoryDateRange(
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            DateTimeOffset.UtcNow.AddDays(2),
            "확장 활동 범위"),
        TimeZoneInfo.Utc);
    Assert(extendedActivity.Sum(day => day.OpenCount) == databaseDiagnostics.StoredEvents,
        "366일을 넘는 활동 범위의 대체 집계가 전체 이벤트를 보존하지 못했습니다.");
    Assert(databaseDiagnostics.UniqueItems > 0 && databaseDiagnostics.StoredEvents > 0,
        "데이터베이스 진단 통계를 읽지 못했습니다.");
    Assert(databaseDiagnostics.EstimatedEvents == 6,
        "추정 수집원 이벤트가 진단 통계에 정확히 집계되지 않았습니다.");
    var sourceDiagnostics = await database.GetSourceDiagnosticsAsync();
    Assert(sourceDiagnostics.All(item => item.ItemCount > 0 && item.OpenCount >= 0) &&
           sourceDiagnostics.Sum(item => item.OpenCount) == databaseDiagnostics.TotalOpenCount &&
           sourceDiagnostics.Sum(item => item.ExactOpenCount) +
               sourceDiagnostics.Sum(item => item.EstimatedOpenCount) ==
               databaseDiagnostics.TotalOpenCount &&
           sourceDiagnostics.Sum(item => item.EventCount) == databaseDiagnostics.StoredEvents &&
           sourceDiagnostics.Sum(item => item.EstimatedEvents) == databaseDiagnostics.EstimatedEvents,
        "수집원별 진단 통계가 전체 DB 통계와 일치하지 않습니다.");
    var jumpSourceDiagnostics = sourceDiagnostics.Single(item => item.Source == CollectionSource.JumpList);
    Assert(jumpSourceDiagnostics.ItemCount > 0 && jumpSourceDiagnostics.EstimatedItems > 0 &&
           jumpSourceDiagnostics.EventCount > 0 && jumpSourceDiagnostics.EstimatedEvents > 0,
        "Jump List 수집원 진단 통계가 비어 있습니다.");
    var recentSourceDiagnostics = sourceDiagnostics.Single(item => item.Source == CollectionSource.Recent);
    Assert(recentSourceDiagnostics.ItemCount > jumpSourceDiagnostics.ItemCount &&
           recentSourceDiagnostics.ExactItems > 0,
        "최근 항목 수집원 진단 통계가 올바르지 않습니다.");

    var formulaLikeName = "=HYPERLINK(\"https://example.invalid\")";
    await database.UpsertAsync(new RecentItemCandidate(
        Path.Combine(testRoot, "formula-like.csv"), formulaLikeName, "CSV", "파일",
        Path.Combine(testRoot, "formula-like.lnk"), DateTimeOffset.UtcNow, false));
    var exportDiagnostics = await database.GetDiagnosticsAsync();
    var csvExportPath = Path.Combine(testRoot, "exports", "history.csv");
    var jsonExportPath = Path.Combine(testRoot, "exports", "history.json");
    await database.ExportToAsync(csvExportPath, "csv");
    await database.ExportToAsync(jsonExportPath, ".json");
    var csvText = await File.ReadAllTextAsync(csvExportPath);
    Assert(csvText.Contains("'=HYPERLINK", StringComparison.Ordinal),
        "CSV 내보내기에서 스프레드시트 수식 입력을 안전하게 처리하지 않았습니다.");
    Assert(csvText.Contains("ItemCollectionSource,ItemConfidence,EventOpenedUtc,EventSourceLinkPath," +
                            "EventIsEstimated,EventCollectionSource,EventConfidence", StringComparison.Ordinal),
        "CSV 내보내기에 수집원·신뢰도 열이 없습니다.");
    Assert(csvText.Contains("ItemAppId,ItemApplicationName,ItemApplicationSource," +
                            "EventAppId,EventApplicationName,EventApplicationSource", StringComparison.Ordinal),
        "CSV 내보내기에 애플리케이션 식별 열이 없습니다.");
    Assert(csvText.Contains("ItemCollectionSources", StringComparison.Ordinal) &&
           csvText.Contains("\"recent;recentdocs;jumplist\"", StringComparison.Ordinal),
        "CSV 내보내기에 항목의 전체 수집원 목록이 없습니다.");
    Assert(csvText.Contains("ItemCollectionSourceDetails", StringComparison.Ordinal) &&
           csvText.Contains("\"\"applicationName\"\":\"\"Jump App\"\"", StringComparison.Ordinal),
        "CSV 내보내기에 수집원별 상세 집계가 없습니다.");
    Assert(csvText.Contains("\"jumplist\",\"estimated\"", StringComparison.Ordinal) &&
           csvText.Contains("\"Estimated App\"", StringComparison.Ordinal),
        "CSV 내보내기에 추정 Jump List 수집원·신뢰도·앱 정보가 기록되지 않았습니다.");
    Assert(csvText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length ==
           exportDiagnostics.StoredEvents + 1,
        "CSV 내보내기에 개별 열기 이벤트 전체가 들어가지 않았습니다.");
    using (var jsonDocument = JsonDocument.Parse(await File.ReadAllTextAsync(jsonExportPath)))
    {
        var root = jsonDocument.RootElement;
        Assert(root.GetProperty("schemaVersion").GetInt32() == 1,
            "JSON 내보내기에 스키마 버전이 없습니다.");
        var items = root.GetProperty("items").EnumerateArray().ToArray();
        var formulaItem = items.Single(item => item.GetProperty("displayName").GetString() == formulaLikeName);
        Assert(formulaItem.GetProperty("events").GetArrayLength() == 1,
            "JSON 내보내기에 개별 열기 이벤트가 들어가지 않았습니다.");
        var estimatedItem = items.Single(item =>
            item.GetProperty("displayName").GetString() == "estimated-jump.txt");
        Assert(estimatedItem.GetProperty("collectionSource").GetString() == "jumplist" &&
               estimatedItem.GetProperty("confidence").GetString() == "estimated",
            "JSON 내보내기의 항목 수집원·신뢰도가 저장 값과 다릅니다.");
        Assert(estimatedItem.GetProperty("collectionSources").EnumerateArray()
                   .Select(source => source.GetString()).SequenceEqual(new[] { "jumplist" }),
            "JSON 내보내기의 단일 수집원 목록이 올바르지 않습니다.");
        var combinedSourcesItem = items.Single(item =>
            item.GetProperty("displayName").GetString() == "jumplist-only.txt");
        Assert(combinedSourcesItem.GetProperty("collectionSources").EnumerateArray()
                   .Select(source => source.GetString())
                   .SequenceEqual(new[] { "recent", "recentdocs", "jumplist" }),
            "JSON 내보내기의 다중 수집원 목록이 올바르지 않습니다.");
        var aggregationItem = items.Single(item =>
            item.GetProperty("displayName").GetString() == "aggregation.txt");
        var aggregationDetails = aggregationItem.GetProperty("collectionSourceDetails")
            .EnumerateArray().ToArray();
        Assert(aggregationItem.GetProperty("collectionSources").EnumerateArray()
                   .Select(source => source.GetString()).SequenceEqual(new[] { "recent", "jumplist" }) &&
               aggregationDetails.Length == 2 &&
               aggregationDetails[0].GetProperty("source").GetString() == "recent" &&
               aggregationDetails[0].GetProperty("openCount").GetInt32() == 2 &&
               aggregationDetails[0].GetProperty("exact").GetInt32() == 2 &&
               aggregationDetails[0].GetProperty("estimated").GetInt32() == 0 &&
               aggregationDetails[0].GetProperty("applicationName").GetString() == "Second App" &&
               aggregationDetails[1].GetProperty("source").GetString() == "jumplist" &&
               aggregationDetails[1].GetProperty("openCount").GetInt32() == 1 &&
               aggregationDetails[1].GetProperty("exact").GetInt32() == 0 &&
               aggregationDetails[1].GetProperty("estimated").GetInt32() == 1 &&
               aggregationDetails[1].GetProperty("applicationName").GetString() == "Jump App",
            "JSON 내보내기의 수집원별 상세 집계가 올바르지 않습니다.");
        Assert(estimatedItem.GetProperty("appId").GetString() == "abcdef0123456789" &&
               estimatedItem.GetProperty("applicationName").GetString() == "Estimated App" &&
               estimatedItem.GetProperty("applicationSource").GetString() == "catalog",
            "JSON 내보내기의 애플리케이션 식별 정보가 저장 값과 다릅니다.");
        var estimatedEvent = estimatedItem.GetProperty("events")[0];
        Assert(estimatedEvent.GetProperty("collectionSource").GetString() == "jumplist" &&
               estimatedEvent.GetProperty("confidence").GetString() == "estimated" &&
               estimatedEvent.GetProperty("isEstimated").GetBoolean(),
            "JSON 내보내기의 이벤트 수집원·신뢰도가 저장 값과 다릅니다.");
        Assert(estimatedEvent.GetProperty("applicationName").GetString() == "Estimated App",
            "JSON 내보내기의 이벤트 애플리케이션 정보가 저장 값과 다릅니다.");
        Assert(items.Sum(item => item.GetProperty("events").GetArrayLength()) ==
               exportDiagnostics.StoredEvents,
            "JSON 내보내기에 전체 열기 이벤트가 들어가지 않았습니다.");
    }
    var formulaSearchItem = (await database.SearchAsync("formula-like", null)).Single();
    var searchCsvPath = Path.Combine(testRoot, "exports", "search-results.csv");
    var searchJsonPath = Path.Combine(testRoot, "exports", "search-results.json");
    await database.ExportItemsToAsync(searchCsvPath, "csv", [formulaSearchItem.Id]);
    await database.ExportItemsToAsync(searchJsonPath, "json", [formulaSearchItem.Id]);
    Assert((await File.ReadAllTextAsync(searchCsvPath)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length == 2,
        "검색 결과 CSV에 선택한 항목만 포함되지 않았습니다.");
    using (var searchJsonDocument = JsonDocument.Parse(await File.ReadAllTextAsync(searchJsonPath)))
    {
        var exportedItems = searchJsonDocument.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert(exportedItems.Length == 1 &&
               exportedItems[0].GetProperty("displayName").GetString() == formulaLikeName &&
               exportedItems[0].GetProperty("events").GetArrayLength() == 1,
            "검색 결과 JSON에 선택 항목과 전체 열기 이력을 내보내지 못했습니다.");
    }
    await AssertThrowsAsync(
        () => database.ExportItemsToAsync(Path.Combine(testRoot, "exports", "empty.json"), "json", []),
        "빈 검색 결과 내보내기를 거부하지 않았습니다.");

    var preBackupItemCount = (await database.GetStatsAsync()).UniqueItems;
    var filteredJsonExport = Path.Combine(testRoot, "exports", "filtered.json");
    var filteredCsvExport = Path.Combine(testRoot, "exports", "filtered.csv");
    var exportFilters = new HistoryFilters("*.TXT", false, Path.Combine(testRoot, "timeline"));
    await database.ExportSearchToAsync(filteredJsonExport, "json", "boundary *.txt", boundaryRange, exportFilters);
    await database.ExportSearchToAsync(filteredCsvExport, "csv", "boundary *.txt", boundaryRange, exportFilters);
    using (var filteredDocument = JsonDocument.Parse(await File.ReadAllTextAsync(filteredJsonExport)))
    {
        var filteredItems = filteredDocument.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert(filteredItems.Length == 1 && filteredItems[0].GetProperty("openCount").GetInt32() == 3,
            "필터 내보내기가 항목의 전체 기간 요약을 유지하지 못했습니다.");
        var filteredEvents = filteredItems[0].GetProperty("events").EnumerateArray()
            .Select(item => item.GetProperty("openedUtc").GetDateTimeOffset()).ToArray();
        Assert(filteredEvents.SequenceEqual(new[] { boundaryStart, boundaryEnd.AddTicks(-1) }),
            "필터 내보내기가 시작 포함·종료 제외 또는 선택 기간의 이력 규칙을 지키지 않았습니다.");
        Assert(filteredDocument.RootElement.GetProperty("eventScope").GetString() == "selectedDateRange" &&
               filteredDocument.RootElement.GetProperty("selection").GetProperty("searchText").GetString() == "boundary *.txt",
            "JSON 내보내기에 날짜 범위와 검색 조건 설명이 없습니다.");
    }
    Assert((await File.ReadAllLinesAsync(filteredCsvExport)).Length == 3,
        "날짜 필터 CSV가 선택 기간 밖의 이벤트를 포함했습니다.");
    await database.ExportSearchToAsync(filteredJsonExport, "json", "daily-notes", null);
    Assert((await ReadExportItemsAsync(filteredJsonExport)).Single().GetProperty("events").GetArrayLength() == 3,
        "날짜 없는 검색 내보내기에 전체 열기 이력이 없습니다.");
    foreach (var incompatibleFilters in new[]
             {
                 new HistoryFilters("pdf"), new HistoryFilters(Exists: true),
                 new HistoryFilters(Folder: Path.Combine(testRoot, "time"))
             })
    {
        await database.ExportSearchToAsync(filteredJsonExport, "json", "boundary", boundaryRange, incompatibleFilters);
        Assert((await ReadExportItemsAsync(filteredJsonExport)).Length == 0,
            "필터 내보내기가 확장자·존재 상태·폴더 조건을 무시했습니다.");
    }
    await database.ExportSearchToAsync(filteredJsonExport, "json", "missing-name", null);
    Assert((await ReadExportItemsAsync(filteredJsonExport)).Length == 0,
        "빈 검색 결과 JSON이 유효한 빈 목록이 아닙니다.");
    await database.ExportSearchToAsync(filteredJsonExport, "json", "", null,
        new HistoryFilters(CollectionSource: CollectionSource.JumpList));
    var sourceFilteredExport = await ReadExportItemsAsync(filteredJsonExport);
    Assert(sourceFilteredExport.Length == 5 &&
           sourceFilteredExport.Any(item =>
               item.GetProperty("displayName").GetString() == "estimated-jump.txt" &&
               item.GetProperty("collectionSource").GetString() == "jumplist") &&
           sourceFilteredExport.Any(item =>
               item.GetProperty("displayName").GetString() == "jumplist-only.txt") &&
           sourceFilteredExport.Any(item =>
               item.GetProperty("displayName").GetString() == "app-tagged.txt") &&
           sourceFilteredExport.Any(item =>
               item.GetProperty("displayName").GetString() == "aggregation.txt") &&
           sourceFilteredExport.Any(item =>
               item.GetProperty("displayName").GetString() == "promotion.txt"),
        "수집원 필터 내보내기가 Jump List 수집원 행이 있는 항목을 모두 포함하지 않았습니다.");
    await database.ExportSearchToAsync(filteredJsonExport, "json", "", null,
        new HistoryFilters(ApplicationName: "Estimated App"));
    var appFilteredExport = await ReadExportItemsAsync(filteredJsonExport);
    Assert(appFilteredExport.Length == 1 &&
           appFilteredExport[0].GetProperty("displayName").GetString() == "estimated-jump.txt" &&
           appFilteredExport[0].GetProperty("applicationName").GetString() == "Estimated App",
        "애플리케이션 필터 내보내기가 지정한 앱의 항목만 포함하지 않았습니다.");
    await database.ExportSearchToAsync(filteredJsonExport, "json",
        "ext:txt app:\"Estimated App\" source:jumplist", null);
    var structuredExport = await ReadExportItemsAsync(filteredJsonExport);
    Assert(structuredExport.Length == 1 &&
           structuredExport[0].GetProperty("displayName").GetString() == "estimated-jump.txt",
        "구조화 검색식 내보내기가 지정한 조건의 항목만 포함하지 않았습니다.");
    await database.ExportSearchToAsync(filteredJsonExport, "json",
        "after:2026-09-01 before:2026-09-02 ext:txt", null);
    var dateStructuredExport = await ReadExportItemsAsync(filteredJsonExport);
    Assert(dateStructuredExport.Length == 2 &&
           dateStructuredExport.Any(item =>
               item.GetProperty("displayName").GetString() == "jumplist-only.txt") &&
           dateStructuredExport.Any(item =>
               item.GetProperty("displayName").GetString() == "app-tagged.txt"),
        "구조화 날짜 검색식 내보내기가 지정한 기간의 항목만 포함하지 않았습니다.");
    await database.ExportSearchToAsync(filteredJsonExport, "json", "", null,
        new HistoryFilters(NoApplication: true));
    var noApplicationExport = await ReadExportItemsAsync(filteredJsonExport);
    Assert(noApplicationExport.Length > 0 &&
           noApplicationExport.All(item =>
               string.IsNullOrWhiteSpace(item.GetProperty("applicationName").GetString())),
        "앱 없음 필터 내보내기가 앱 이름이 없는 항목만 포함하지 않았습니다.");
    await database.ExportSearchToAsync(filteredCsvExport, "csv", "missing-name", null);
    Assert((await File.ReadAllLinesAsync(filteredCsvExport)).Length == 1,
        "빈 검색 결과 CSV가 헤더만 저장하지 않았습니다.");
    await File.WriteAllTextAsync(filteredJsonExport, "preserve previous export");
    await AssertThrowsAsync(() => database.ExportSearchToAsync(filteredJsonExport, "json", "", null,
        new HistoryFilters(Folder: "invalid\0folder")), "잘못된 내보내기 폴더 필터를 거부하지 않았습니다.");
    Assert(await File.ReadAllTextAsync(filteredJsonExport) == "preserve previous export" &&
           Directory.GetFiles(Path.GetDirectoryName(filteredJsonExport)!, "filtered.json.*.tmp").Length == 0,
        "내보내기 실패가 기존 파일을 덮어쓰거나 임시 파일을 남겼습니다.");
    await AssertThrowsAsync(() => database.ExportSearchToAsync(filteredJsonExport, "json", "",
        new HistoryDateRange(boundaryEnd, boundaryStart, "invalid")),
        "역순 날짜 범위 내보내기를 거부하지 않았습니다.");

    await using (var bulkExportDatabase = new RecentDatabase(Path.Combine(testRoot, "bulk-export.db")))
    {
        await bulkExportDatabase.InitializeAsync();
        var bulkExportFolder = Path.Combine(testRoot, "bulk%_export");
        var bulkExportCandidates = Enumerable.Range(0, 1005).Select(index => new RecentItemCandidate(
            Path.Combine(bulkExportFolder, $"bulk_{index:D4}.mp4"), $"bulk_{index:D4}.mp4", "MP4", "파일",
            $"bulk-{index}.lnk", firstDay, false)).ToArray();
        await bulkExportDatabase.UpsertManyAsync(bulkExportCandidates);
        var bulkExportPath = Path.Combine(testRoot, "exports", "bulk.json");
        Assert((await bulkExportDatabase.SearchAsync("*.mp4", null)).Count == 1000,
            "대량 내보내기 테스트의 화면 표시 제한 준비가 실패했습니다.");
        await bulkExportDatabase.ExportSearchToAsync(bulkExportPath, "json", "bulk *.MP4", null,
            new HistoryFilters("mp4", false, bulkExportFolder));
        Assert((await ReadExportItemsAsync(bulkExportPath)).Length == 1005,
            "검색 내보내기가 표시 제한에 잘렸거나 폴더의 LIKE 문자를 올바르게 처리하지 못했습니다.");
        await bulkExportDatabase.ExportSearchToAsync(bulkExportPath, "json", "bulk_000?.mp4", null);
        Assert((await ReadExportItemsAsync(bulkExportPath)).Length == 10,
            "필터 내보내기의 물음표 와일드카드가 검색과 다릅니다.");
    }
    var backupPath = Path.Combine(testRoot, "backups", "findhistory.fhbackup");
    await database.BackupToAsync(backupPath);
    Assert(File.Exists(backupPath), "SQLite Backup API 백업 파일이 생성되지 않았습니다.");
    using (var backupDatabase = new RecentDatabase(backupPath))
    {
        await backupDatabase.InitializeAsync();
        Assert((await backupDatabase.GetStatsAsync()).UniqueItems == preBackupItemCount,
            "백업 파일의 항목 수가 원본과 일치하지 않습니다.");
    }
    await database.UpsertAsync(new RecentItemCandidate(
        Path.Combine(testRoot, "added-after-backup.txt"),
        "added-after-backup.txt",
        "TXT",
        "파일",
        Path.Combine(testRoot, "added-after-backup.lnk"),
        DateTimeOffset.UtcNow,
        false));
    var safetyCopyPath = await database.RestoreFromAsync(backupPath);
    Assert(File.Exists(safetyCopyPath), "복원 전 현재 DB의 안전 사본이 생성되지 않았습니다.");
    Assert((await database.GetStatsAsync()).UniqueItems == preBackupItemCount,
        "복원 후 DB가 백업 시점의 항목 수로 돌아오지 않았습니다.");
    Assert((await database.SearchAsync("added-after-backup", null)).Count == 0,
        "복원 전에 추가한 항목이 백업 복원 후에도 남아 있습니다.");
    var safetyCopyBytes = await File.ReadAllBytesAsync(safetyCopyPath);
    var safetyCopyHash = System.Security.Cryptography.SHA256.HashData(safetyCopyBytes);
    var secondSafetyCopyPath = await database.RestoreFromAsync(backupPath);
    Assert(!string.Equals(safetyCopyPath, secondSafetyCopyPath, StringComparison.OrdinalIgnoreCase) &&
           File.Exists(secondSafetyCopyPath) && File.Exists(safetyCopyPath),
        "반복 복원이 이전 안전 사본을 덮어쓰거나 삭제했습니다.");
    var retainedSafetyCopyBytes = await File.ReadAllBytesAsync(safetyCopyPath);
    var retainedSafetyCopyHash = System.Security.Cryptography.SHA256.HashData(retainedSafetyCopyBytes);
    var repeatedRestoreStats = await database.GetStatsAsync();
    Assert(safetyCopyHash.SequenceEqual(retainedSafetyCopyHash) && repeatedRestoreStats.UniqueItems == preBackupItemCount,
        "반복 복원이 이전 안전 사본 내용 또는 복원 결과를 변경했습니다.");
    var invalidBackupPath = Path.Combine(testRoot, "invalid-backup.db");
    await File.WriteAllTextAsync(invalidBackupPath, "not a database");
    await AssertThrowsAsync(() => database.RestoreFromAsync(invalidBackupPath),
        "잘못된 백업 복원이 실패하지 않았습니다.");
    Assert((await database.GetStatsAsync()).UniqueItems == preBackupItemCount,
        "잘못된 백업 시도가 현재 DB를 변경했습니다.");

    var failedMovePath = Path.Combine(testRoot, "failed-move", "findhistory.db");
    await AssertThrowsAsync(
        () => database.MoveToAsync(failedMovePath, _ => throw new IOException("설정 저장 실패")),
        "설정 저장 실패 시 DB 이동이 중단되지 않았습니다.");
    Assert(string.Equals(database.DatabasePath, originalPath, StringComparison.OrdinalIgnoreCase),
        "설정 저장 실패 뒤 현재 DB 경로가 바뀌었습니다.");
    Assert(File.Exists(originalPath), "설정 저장 실패 뒤 원본 DB가 보존되지 않았습니다.");
    Assert(!File.Exists(failedMovePath), "설정 저장 실패 뒤 이동 대상 DB가 정리되지 않았습니다.");
    Assert((await database.SearchAsync("sample", null)).Count == 1,
        "설정 저장 실패 뒤 원본 DB에서 기존 기록을 읽지 못했습니다.");

    var movedPath = Path.Combine(testRoot, "moved", "findhistory.db");
    var persistedMovePath = string.Empty;
    var previousDatabaseRemoved = await database.MoveToAsync(movedPath, path =>
    {
        Assert(File.Exists(originalPath), "새 경로를 저장하기 전에 원본 DB가 삭제되었습니다.");
        Assert(File.Exists(path), "새 경로를 저장하기 전에 대상 DB가 준비되지 않았습니다.");
        persistedMovePath = path;
    });
    Assert(string.Equals(persistedMovePath, movedPath, StringComparison.OrdinalIgnoreCase),
        "DB 이동 전에 새 경로 설정이 저장되지 않았습니다.");
    Assert(previousDatabaseRemoved, "정상 이동 뒤 이전 DB 파일이 정리되지 않았습니다.");
    Assert(File.Exists(movedPath), "DB 파일이 새 위치로 이동되지 않았습니다.");
    Assert(!File.Exists(originalPath), "이전 위치에 DB 파일이 남아 있습니다.");

    var movedResults = await database.SearchAsync("sample", null);
    Assert(movedResults.Count == 1, "이동한 DB에서 기존 기록을 읽지 못했습니다.");

    var otherPath = Path.Combine(testRoot, "other", "findhistory.db");
    using var otherDatabase = new RecentDatabase(otherPath);
    await otherDatabase.InitializeAsync();
    await otherDatabase.UpsertAsync(new RecentItemCandidate(
        Path.Combine(testRoot, "other.pdf"),
        "other.pdf",
        "PDF",
        "파일",
        Path.Combine(testRoot, "other.lnk"),
        DateTimeOffset.UtcNow,
        false));

    await database.UseAsync(otherPath);
    var switchedResults = await database.SearchAsync("other", null);
    Assert(switchedResults.Count == 1, "기존 DB로 전환하지 못했습니다.");

    var invalidPath = Path.Combine(testRoot, "invalid.db");
    await File.WriteAllTextAsync(invalidPath, "not a sqlite database");
    await AssertThrowsAsync(() => database.UseAsync(invalidPath),
        "잘못된 DB 선택이 실패하지 않았습니다.");
    Assert(string.Equals(database.DatabasePath, otherPath, StringComparison.OrdinalIgnoreCase),
        "잘못된 DB 선택 뒤 현재 DB 경로가 바뀌었습니다.");
    Assert((await database.SearchAsync("other", null)).Count == 1,
        "잘못된 DB 선택 뒤 기존 DB 연결이 손상되었습니다.");

    var malformedSchemaPath = Path.Combine(testRoot, "malformed-schema.db");
    await using (var malformedConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={malformedSchemaPath};Pooling=False"))
    {
        await malformedConnection.OpenAsync();
        await using var malformedCommand = malformedConnection.CreateCommand();
        malformedCommand.CommandText = "CREATE TABLE recent_items (id INTEGER PRIMARY KEY);";
        await malformedCommand.ExecuteNonQueryAsync();
    }
    await AssertThrowsAsync(() => database.UseAsync(malformedSchemaPath),
        "필수 컬럼이 빠진 FindHistory 유사 DB를 허용했습니다.");
    Assert(string.Equals(database.DatabasePath, otherPath, StringComparison.OrdinalIgnoreCase) &&
           (await database.SearchAsync("other", null)).Count == 1,
        "스키마가 잘못된 DB 거부 후 기존 DB 연결이 유지되지 않았습니다.");

    var futureSchemaPath = Path.Combine(testRoot, "future-schema.db");
    await using (var futureConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={futureSchemaPath};Pooling=False"))
    {
        await futureConnection.OpenAsync();
        await using var futureCommand = futureConnection.CreateCommand();
        futureCommand.CommandText = "PRAGMA user_version = 99;";
        await futureCommand.ExecuteNonQueryAsync();
    }
    using (var futureDatabase = new RecentDatabase(futureSchemaPath))
    {
        await AssertThrowsAsync(() => futureDatabase.InitializeAsync(),
            "지원하지 않는 미래 DB 버전을 초기화해 버렸습니다.");
    }
    await using (var futureCheckConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={futureSchemaPath};Pooling=False"))
    {
        await futureCheckConnection.OpenAsync();
        await using var futureCheckCommand = futureCheckConnection.CreateCommand();
        futureCheckCommand.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='recent_items';";
        Assert(Convert.ToInt32(await futureCheckCommand.ExecuteScalarAsync()) == 0,
            "미래 버전을 거부하기 전에 DB 스키마를 수정했습니다.");
    }

    var versionOnePath = Path.Combine(testRoot, "version-one", "findhistory.db");
    Directory.CreateDirectory(Path.GetDirectoryName(versionOnePath)!);
    await using (var versionOneConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={versionOnePath};Pooling=False"))
    {
        await versionOneConnection.OpenAsync();
        await using var versionOneCommand = versionOneConnection.CreateCommand();
        versionOneCommand.CommandText = """
            CREATE TABLE recent_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                target_path TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name TEXT NOT NULL,
                extension TEXT NOT NULL,
                item_kind TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                last_link_write_utc TEXT NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 1,
                exists_flag INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE open_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                recent_item_id INTEGER NOT NULL,
                opened_utc TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                is_estimated INTEGER NOT NULL DEFAULT 0,
                UNIQUE(recent_item_id, opened_utc),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );
            CREATE TABLE history_stats (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                unique_items INTEGER NOT NULL,
                total_open_count INTEGER NOT NULL
            );
            INSERT INTO recent_items (
                id, target_path, display_name, extension, item_kind, source_link_path,
                first_seen_utc, last_seen_utc, last_link_write_utc, open_count, exists_flag)
            VALUES (1, 'v1-item.txt', 'v1-item.txt', 'TXT', '파일', 'v1-item.lnk',
                    '2026-07-01T12:00:00.0000000+00:00',
                    '2026-07-01T12:00:00.0000000+00:00',
                    '2026-07-01T12:00:00.0000000+00:00', 3, 1);
            INSERT INTO open_events (recent_item_id, opened_utc, source_link_path, is_estimated)
            VALUES (1, '2026-07-01T12:00:00.0000000+00:00', 'v1-item.lnk', 0),
                   (1, '2026-06-30T12:00:00.0000000+00:00', 'v1-item.lnk', 1);
            INSERT INTO history_stats (id, unique_items, total_open_count) VALUES (1, 1, 3);
            PRAGMA user_version = 1;
            """;
        await versionOneCommand.ExecuteNonQueryAsync();
    }
    using (var versionOneDatabase = new RecentDatabase(versionOnePath))
    {
        await versionOneDatabase.InitializeAsync();
        var migratedDiagnostics = await versionOneDatabase.GetDiagnosticsAsync();
        Assert(migratedDiagnostics.UniqueItems == 1 && migratedDiagnostics.TotalOpenCount == 3 &&
               migratedDiagnostics.StoredEvents == 2 && migratedDiagnostics.EstimatedEvents == 1,
            "버전 1 DB의 진단 카운터를 정확히 이관하지 못했습니다.");
        var migratedSourceItem = (await versionOneDatabase.SearchAsync("v1-item", null)).Single();
        Assert(migratedSourceItem.Source == CollectionSource.Recent &&
               migratedSourceItem.Confidence == RecordConfidence.Exact,
            "버전 1 DB의 기존 항목에 수집원·신뢰도 기본값이 적용되지 않았습니다.");
        var versionOneRows = await ReadAllSourceRowsAsync(versionOnePath, "v1-item.txt");
        Assert(versionOneRows.Length == 1 &&
               versionOneRows[0] is { Source: "recent", OpenCount: 3, Exact: 1, Estimated: 2,
                   Confidence: "exact" },
            "버전 1 DB의 정확/추정 이벤트 집계 또는 레거시 열기 횟수 보존이 올바르지 않습니다.");
        await AssertSourceModelAsync(versionOnePath, "버전 1");
        Assert((await versionOneDatabase.SearchAsync("v1-item", null)).Count == 1,
            "버전 1 DB 이관 후 FTS 검색이 동작하지 않습니다.");
    }

    var versionTwoPath = Path.Combine(testRoot, "version-two", "findhistory.db");
    Directory.CreateDirectory(Path.GetDirectoryName(versionTwoPath)!);
    await using (var versionTwoConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={versionTwoPath};Pooling=False"))
    {
        await versionTwoConnection.OpenAsync();
        await using var versionTwoCommand = versionTwoConnection.CreateCommand();
        versionTwoCommand.CommandText = """
            CREATE TABLE recent_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                target_path TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name TEXT NOT NULL,
                extension TEXT NOT NULL,
                item_kind TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                last_link_write_utc TEXT NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 1,
                exists_flag INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE open_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                recent_item_id INTEGER NOT NULL,
                opened_utc TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                is_estimated INTEGER NOT NULL DEFAULT 0,
                UNIQUE(recent_item_id, opened_utc),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );
            CREATE TABLE history_stats (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                unique_items INTEGER NOT NULL,
                total_open_count INTEGER NOT NULL,
                stored_events INTEGER NOT NULL DEFAULT 0,
                estimated_events INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO recent_items (
                id, target_path, display_name, extension, item_kind, source_link_path,
                first_seen_utc, last_seen_utc, last_link_write_utc, open_count, exists_flag)
            VALUES (1, 'v2-exact.txt', 'v2-exact.txt', 'TXT', '파일', 'v2-exact.lnk',
                    '2026-07-01T12:00:00.0000000+00:00',
                    '2026-07-02T12:00:00.0000000+00:00',
                    '2026-07-02T12:00:00.0000000+00:00', 2, 1);
            INSERT INTO open_events (recent_item_id, opened_utc, source_link_path, is_estimated)
            VALUES (1, '2026-07-02T12:00:00.0000000+00:00', 'v2-exact.lnk', 0),
                   (1, '2026-07-01T12:00:00.0000000+00:00', 'v2-exact.lnk', 1);
            INSERT INTO history_stats (id, unique_items, total_open_count, stored_events, estimated_events)
            VALUES (1, 1, 2, 2, 1);
            PRAGMA user_version = 2;
            """;
        await versionTwoCommand.ExecuteNonQueryAsync();
    }
    using (var versionTwoDatabase = new RecentDatabase(versionTwoPath))
    {
        await versionTwoDatabase.InitializeAsync();
        var versionTwoItem = (await versionTwoDatabase.SearchAsync("v2-exact", null)).Single();
        Assert(versionTwoItem.Source == CollectionSource.Recent &&
               versionTwoItem.Confidence == RecordConfidence.Exact,
            "버전 2 DB의 정확한 이벤트가 정확 신뢰도로 이관되지 않았습니다.");
        var versionTwoDiagnostics = await versionTwoDatabase.GetDiagnosticsAsync();
        Assert(versionTwoDiagnostics.StoredEvents == 2 && versionTwoDiagnostics.EstimatedEvents == 1,
            "버전 2 DB의 이벤트 통계가 보존되지 않았습니다.");
        await using var versionTwoSchemaConnection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={versionTwoPath};Pooling=False");
        await versionTwoSchemaConnection.OpenAsync();
        await using var versionTwoSchemaCommand = versionTwoSchemaConnection.CreateCommand();
        versionTwoSchemaCommand.CommandText = "PRAGMA user_version;";
        Assert(Convert.ToInt32(await versionTwoSchemaCommand.ExecuteScalarAsync()) == 7,
            "버전 2 DB가 최신 스키마 버전으로 이관되지 않았습니다.");
        var versionTwoRows = await ReadAllSourceRowsAsync(versionTwoPath, "v2-exact.txt");
        Assert(versionTwoRows.Length == 1 &&
               versionTwoRows[0] is { Source: "recent", OpenCount: 2, Exact: 1, Estimated: 1,
                   Confidence: "exact" },
            "버전 2 DB의 정확/추정 이벤트 집계가 올바르지 않습니다.");
        await AssertSourceModelAsync(versionTwoPath, "버전 2");
        Assert((await versionTwoDatabase.SearchAsync("v2-exact", null)).Count == 1,
            "버전 2 DB 이관 후 검색이 동작하지 않습니다.");
    }

    var versionThreePath = Path.Combine(testRoot, "version-three", "findhistory.db");
    Directory.CreateDirectory(Path.GetDirectoryName(versionThreePath)!);
    await using (var versionThreeConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={versionThreePath};Pooling=False"))
    {
        await versionThreeConnection.OpenAsync();
        await using var versionThreeCommand = versionThreeConnection.CreateCommand();
        versionThreeCommand.CommandText = """
            CREATE TABLE recent_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                target_path TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name TEXT NOT NULL,
                extension TEXT NOT NULL,
                item_kind TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                last_link_write_utc TEXT NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 1,
                exists_flag INTEGER NOT NULL DEFAULT 1,
                collection_source TEXT NOT NULL DEFAULT 'recent',
                confidence TEXT NOT NULL DEFAULT 'exact'
            );
            CREATE TABLE open_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                recent_item_id INTEGER NOT NULL,
                opened_utc TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                collection_source TEXT NOT NULL DEFAULT 'recent',
                is_estimated INTEGER NOT NULL DEFAULT 0,
                UNIQUE(recent_item_id, opened_utc),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );
            CREATE TABLE history_stats (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                unique_items INTEGER NOT NULL,
                total_open_count INTEGER NOT NULL,
                stored_events INTEGER NOT NULL DEFAULT 0,
                estimated_events INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO recent_items (
                id, target_path, display_name, extension, item_kind, source_link_path,
                first_seen_utc, last_seen_utc, last_link_write_utc, open_count, exists_flag,
                collection_source, confidence)
            VALUES (1, 'v3-item.txt', 'v3-item.txt', 'TXT', '파일', 'v3-item.lnk',
                    '2026-07-03T12:00:00.0000000+00:00',
                    '2026-07-03T12:00:00.0000000+00:00',
                    '2026-07-03T12:00:00.0000000+00:00', 1, 1, 'jumplist', 'estimated');
            INSERT INTO open_events (
                recent_item_id, opened_utc, source_link_path, collection_source, is_estimated)
            VALUES (1, '2026-07-03T12:00:00.0000000+00:00', 'v3-item.lnk', 'jumplist', 1);
            INSERT INTO history_stats (id, unique_items, total_open_count, stored_events, estimated_events)
            VALUES (1, 1, 1, 1, 1);
            PRAGMA user_version = 3;
            """;
        await versionThreeCommand.ExecuteNonQueryAsync();
    }
    using (var versionThreeDatabase = new RecentDatabase(versionThreePath))
    {
        await versionThreeDatabase.InitializeAsync();
        var versionThreeItem = (await versionThreeDatabase.SearchAsync("v3-item", null)).Single();
        Assert(versionThreeItem.Source == CollectionSource.JumpList &&
               versionThreeItem.Confidence == RecordConfidence.Estimated &&
               versionThreeItem.AppId is null &&
               versionThreeItem.ApplicationName is null,
            "버전 3 DB의 수집원·신뢰도가 보존되지 않았거나 앱 필드 기본값이 잘못되었습니다.");
        await using var versionThreeSchemaConnection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={versionThreePath};Pooling=False");
        await versionThreeSchemaConnection.OpenAsync();
        await using var versionThreeSchemaCommand = versionThreeSchemaConnection.CreateCommand();
        versionThreeSchemaCommand.CommandText = "PRAGMA user_version;";
        Assert(Convert.ToInt32(await versionThreeSchemaCommand.ExecuteScalarAsync()) == 7,
            "버전 3 DB가 최신 스키마 버전으로 이관되지 않았습니다.");
        versionThreeSchemaCommand.CommandText = "PRAGMA table_info(recent_items);";
        var versionThreeColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var columnReader = await versionThreeSchemaCommand.ExecuteReaderAsync())
        {
            while (await columnReader.ReadAsync())
            {
                versionThreeColumns.Add(columnReader.GetString(1));
            }
        }
        Assert(versionThreeColumns.Contains("app_id") &&
               versionThreeColumns.Contains("application_name") &&
               versionThreeColumns.Contains("application_source"),
            "애플리케이션 식별 열이 기존 DB에 추가되지 않았습니다.");
        var versionThreeRows = await ReadAllSourceRowsAsync(versionThreePath, "v3-item.txt");
        Assert(versionThreeRows.Length == 1 &&
               versionThreeRows[0] is { Source: "jumplist", OpenCount: 1, Exact: 0, Estimated: 1,
                   Confidence: "estimated" },
            "버전 3 DB의 추정 수집원 집계가 올바르지 않습니다.");
        await AssertSourceModelAsync(versionThreePath, "버전 3");
        Assert((await versionThreeDatabase.SearchAsync("v3-item", null)).Count == 1,
            "버전 3 DB 이관 후 검색이 동작하지 않습니다.");
    }

    var versionFivePath = Path.Combine(testRoot, "version-five", "findhistory.db");
    Directory.CreateDirectory(Path.GetDirectoryName(versionFivePath)!);
    await using (var versionFiveConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={versionFivePath};Pooling=False"))
    {
        await versionFiveConnection.OpenAsync();
        await using var versionFiveCommand = versionFiveConnection.CreateCommand();
        versionFiveCommand.CommandText = """
            CREATE TABLE recent_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                target_path TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name TEXT NOT NULL,
                extension TEXT NOT NULL,
                item_kind TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                last_link_write_utc TEXT NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 1,
                exists_flag INTEGER NOT NULL DEFAULT 1,
                collection_source TEXT NOT NULL DEFAULT 'recent',
                confidence TEXT NOT NULL DEFAULT 'exact',
                app_id TEXT,
                application_name TEXT,
                application_source TEXT
            );
            CREATE TABLE open_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                recent_item_id INTEGER NOT NULL,
                opened_utc TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                collection_source TEXT NOT NULL DEFAULT 'recent',
                app_id TEXT,
                application_name TEXT,
                application_source TEXT,
                is_estimated INTEGER NOT NULL DEFAULT 0,
                UNIQUE(recent_item_id, opened_utc),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );
            CREATE TABLE history_stats (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                unique_items INTEGER NOT NULL,
                total_open_count INTEGER NOT NULL,
                stored_events INTEGER NOT NULL DEFAULT 0,
                estimated_events INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO recent_items (
                id, target_path, display_name, extension, item_kind, source_link_path,
                first_seen_utc, last_seen_utc, last_link_write_utc, open_count, exists_flag,
                collection_source, confidence, app_id, application_name, application_source)
            VALUES (1, 'v5-item.txt', 'v5-item.txt', 'TXT', '파일', 'v5-item.lnk',
                    '2026-07-05T10:00:00.0000000+00:00',
                    '2026-07-05T11:00:00.0000000+00:00',
                    '2026-07-05T11:00:00.0000000+00:00', 5, 1,
                    'recent', 'exact', '0123456789abcdef', 'V5 App', 'catalog');
            INSERT INTO open_events (
                recent_item_id, opened_utc, source_link_path, collection_source,
                app_id, application_name, application_source, is_estimated)
            VALUES (1, '2026-07-05T10:00:00.0000000+00:00', 'v5-item.lnk', 'recent',
                    '0123456789abcdef', 'V5 App', 'catalog', 0),
                   (1, '2026-07-05T11:00:00.0000000+00:00', 'v5-item.lnk', 'recent',
                    '0123456789abcdef', 'V5 App', 'catalog', 0),
                   (1, '2026-07-04T09:00:00.0000000+00:00', 'v5-jump.lnk', 'jumplist',
                    NULL, NULL, NULL, 1);
            INSERT INTO history_stats (id, unique_items, total_open_count, stored_events, estimated_events)
            VALUES (1, 1, 5, 3, 1);
            PRAGMA user_version = 5;
            """;
        await versionFiveCommand.ExecuteNonQueryAsync();
    }
    using (var versionFiveDatabase = new RecentDatabase(versionFivePath))
    {
        await versionFiveDatabase.InitializeAsync();
        var versionFiveItem = (await versionFiveDatabase.SearchAsync("v5-item", null)).Single();
        Assert(versionFiveItem.OpenCount == 5 &&
               versionFiveItem.Confidence == RecordConfidence.Exact &&
               versionFiveItem.ApplicationName == "V5 App",
            "버전 5 DB의 항목 합계·신뢰도·앱 정보가 보존되지 않았습니다.");
        var versionFiveDiagnostics = await versionFiveDatabase.GetDiagnosticsAsync();
        Assert(versionFiveDiagnostics.TotalOpenCount == 5 &&
               versionFiveDiagnostics.StoredEvents == 3 &&
               versionFiveDiagnostics.EstimatedEvents == 1,
            "버전 5 DB의 열기 횟수 또는 이벤트 통계가 보존되지 않았습니다.");
        var versionFiveRows = await ReadAllSourceRowsAsync(versionFivePath, "v5-item.txt");
        Assert(versionFiveRows.Length == 2 &&
               versionFiveRows.Single(row => row.Source == "recent") is
                   { OpenCount: 4, Exact: 2, Estimated: 2, Confidence: "exact", AppName: "V5 App" } &&
               versionFiveRows.Single(row => row.Source == "jumplist") is
                   { OpenCount: 1, Exact: 0, Estimated: 1, Confidence: "estimated" },
            "버전 5 DB의 수집원별 정확/추정 횟수 또는 레거시 차액 배분이 올바르지 않습니다.");
        await AssertSourceModelAsync(versionFivePath, "버전 5");
        await using var versionFiveSchemaConnection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={versionFivePath};Pooling=False");
        await versionFiveSchemaConnection.OpenAsync();
        await using var versionFiveSchemaCommand = versionFiveSchemaConnection.CreateCommand();
        versionFiveSchemaCommand.CommandText = "PRAGMA user_version;";
        Assert(Convert.ToInt32(await versionFiveSchemaCommand.ExecuteScalarAsync()) == 7,
            "버전 5 DB가 최신 스키마 버전으로 이관되지 않았습니다.");
        Assert(versionFiveRows.Length >= 1, "버전 5 DB의 수집원 행이 생성되지 않았습니다.");
    }

    var versionSixPath = Path.Combine(testRoot, "version-six", "findhistory.db");
    Directory.CreateDirectory(Path.GetDirectoryName(versionSixPath)!);
    await using (var versionSixConnection = new SqliteConnection(
                     $"Data Source={versionSixPath};Pooling=False"))
    {
        await versionSixConnection.OpenAsync();
        await using var versionSixCommand = versionSixConnection.CreateCommand();
        versionSixCommand.CommandText = """
            CREATE TABLE recent_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                target_path TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name TEXT NOT NULL,
                extension TEXT NOT NULL,
                item_kind TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                last_link_write_utc TEXT NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 1,
                exists_flag INTEGER NOT NULL DEFAULT 1,
                collection_source TEXT NOT NULL DEFAULT 'recent',
                confidence TEXT NOT NULL DEFAULT 'exact',
                app_id TEXT,
                application_name TEXT,
                application_source TEXT
            );
            CREATE TABLE open_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                recent_item_id INTEGER NOT NULL,
                opened_utc TEXT NOT NULL,
                source_link_path TEXT NOT NULL,
                collection_source TEXT NOT NULL DEFAULT 'recent',
                app_id TEXT,
                application_name TEXT,
                application_source TEXT,
                is_estimated INTEGER NOT NULL DEFAULT 0,
                UNIQUE(recent_item_id, opened_utc),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );
            CREATE TABLE recent_item_sources (
                recent_item_id INTEGER NOT NULL,
                collection_source TEXT NOT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 0,
                exact_open_count INTEGER NOT NULL DEFAULT 0,
                estimated_open_count INTEGER NOT NULL DEFAULT 0,
                confidence TEXT NOT NULL DEFAULT 'estimated',
                app_id TEXT,
                application_name TEXT,
                application_source TEXT,
                source_link_path TEXT NOT NULL,
                PRIMARY KEY (recent_item_id, collection_source),
                FOREIGN KEY(recent_item_id) REFERENCES recent_items(id) ON DELETE CASCADE
            );
            CREATE TABLE history_stats (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                unique_items INTEGER NOT NULL,
                total_open_count INTEGER NOT NULL,
                stored_events INTEGER NOT NULL DEFAULT 0,
                estimated_events INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO recent_items (
                id, target_path, display_name, extension, item_kind, source_link_path,
                first_seen_utc, last_seen_utc, last_link_write_utc, open_count, exists_flag,
                collection_source, confidence, app_id, application_name, application_source)
            VALUES (1, 'v6-item.txt', 'v6-item.txt', 'TXT', '파일', 'v6-item.lnk',
                    '2026-07-06T11:00:00.0000000+00:00',
                    '2026-07-06T11:00:00.0000000+00:00',
                    '2026-07-06T11:00:00.0000000+00:00', 1, 1,
                    'recent', 'exact', '0123456789abcdef', 'V6 App', 'catalog');
            INSERT INTO open_events (
                recent_item_id, opened_utc, source_link_path, collection_source,
                app_id, application_name, application_source, is_estimated)
            VALUES (1, '2026-07-06T11:00:00.0000000+00:00', 'v6-item.lnk', 'recent',
                    '0123456789abcdef', 'V6 App', 'catalog', 0);
            INSERT INTO recent_item_sources (
                recent_item_id, collection_source, first_seen_utc, last_seen_utc,
                open_count, exact_open_count, estimated_open_count, confidence,
                app_id, application_name, application_source, source_link_path)
            VALUES (1, 'recent', '2026-07-06T11:00:00.0000000+00:00',
                    '2026-07-06T11:00:00.0000000+00:00', 1, 1, 0, 'exact',
                    '0123456789abcdef', 'V6 App', 'catalog', 'v6-item.lnk');
            INSERT INTO history_stats (id, unique_items, total_open_count, stored_events, estimated_events)
            VALUES (1, 1, 1, 1, 0);
            PRAGMA user_version = 6;
            """;
        await versionSixCommand.ExecuteNonQueryAsync();
    }
    using (var versionSixDatabase = new RecentDatabase(versionSixPath))
    {
        await versionSixDatabase.InitializeAsync();
        var versionSixItem = (await versionSixDatabase.SearchAsync("v6-item", null)).Single();
        Assert(versionSixItem is
                   { OpenCount: 1, Source: CollectionSource.Recent, Confidence: RecordConfidence.Exact,
                     ApplicationName: "V6 App" },
            "버전 6 DB의 기존 기록이 보존되지 않았습니다.");
        await using (var versionSixSchemaConnection = new SqliteConnection(
                         $"Data Source={versionSixPath};Pooling=False"))
        {
            await versionSixSchemaConnection.OpenAsync();
            await using var versionSixSchemaCommand = versionSixSchemaConnection.CreateCommand();
            versionSixSchemaCommand.CommandText = "PRAGMA user_version;";
            Assert(Convert.ToInt32(await versionSixSchemaCommand.ExecuteScalarAsync()) == 7,
                "버전 6 DB가 최신 스키마 버전으로 이관되지 않았습니다.");
            versionSixSchemaCommand.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='deleted_items';";
            Assert(Convert.ToInt32(await versionSixSchemaCommand.ExecuteScalarAsync()) == 1,
                "버전 6 DB 이관 시 deleted_items 테이블이 생성되지 않았습니다.");
        }
        await AssertSourceModelAsync(versionSixPath, "버전 6");
        var migratedDeletion = await versionSixDatabase.DeleteHistoryItemsByIdsAsync([versionSixItem.Id]);
        var migratedTombstones = await versionSixDatabase.GetDeletionTombstonesAsync();
        Assert(migratedDeletion.DeletedItems == 1 && migratedTombstones.Count == 1,
            "버전 6에서 이관한 DB의 기록 삭제가 동작하지 않았습니다.");
        await AssertFtsIntegrityAsync(versionSixPath);
    }

    var ftsUpgradePath = Path.Combine(testRoot, "fts-upgrade", "findhistory.db");
    Directory.CreateDirectory(Path.GetDirectoryName(ftsUpgradePath)!);
    await using (var ftsSeedDatabase = new RecentDatabase(ftsUpgradePath))
    {
        await ftsSeedDatabase.InitializeAsync();
        await ftsSeedDatabase.UpsertAsync(new RecentItemCandidate(
            Path.Combine(testRoot, "fts-target.txt"), "fts-target.txt", "TXT", "파일",
            "fts-source.lnk", new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero), true,
            CollectionSource.JumpList, RecordConfidence.Estimated,
            "0123456789abcdef", "Fts App", "catalog"));
    }
    await using (var ftsLegacyConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={ftsUpgradePath};Pooling=False"))
    {
        await ftsLegacyConnection.OpenAsync();
        await using var ftsLegacyCommand = ftsLegacyConnection.CreateCommand();
        ftsLegacyCommand.CommandText = """
            DROP TRIGGER IF EXISTS recent_items_fts_ai;
            DROP TRIGGER IF EXISTS recent_items_fts_ad;
            DROP TRIGGER IF EXISTS recent_items_fts_au;
            DROP TABLE IF EXISTS recent_items_fts;
            CREATE VIRTUAL TABLE recent_items_fts USING fts5(
                display_name, target_path,
                content='recent_items', content_rowid='id', tokenize='trigram');
            INSERT INTO recent_items_fts(recent_items_fts) VALUES('rebuild');
            PRAGMA user_version = 4;
            """;
        await ftsLegacyCommand.ExecuteNonQueryAsync();
    }
    using (var ftsUpgradeDatabase = new RecentDatabase(ftsUpgradePath))
    {
        await ftsUpgradeDatabase.InitializeAsync();
        Assert((await ftsUpgradeDatabase.SearchAsync("Fts App", null)).Count == 1,
            "기존 FTS 인덱스가 애플리케이션 이름 열로 재구축되지 않았습니다.");
        await using var ftsSchemaConnection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={ftsUpgradePath};Pooling=False");
        await ftsSchemaConnection.OpenAsync();
        await using var ftsSchemaCommand = ftsSchemaConnection.CreateCommand();
        ftsSchemaCommand.CommandText =
            "SELECT COUNT(*) FROM pragma_table_info('recent_items_fts') WHERE name='application_name';";
        Assert(Convert.ToInt32(await ftsSchemaCommand.ExecuteScalarAsync()) == 1,
            "FTS 인덱스에 애플리케이션 이름 열이 없습니다.");
        ftsSchemaCommand.CommandText = "PRAGMA user_version;";
        Assert(Convert.ToInt32(await ftsSchemaCommand.ExecuteScalarAsync()) == 7,
            "FTS 재구축 후 스키마 버전이 기록되지 않았습니다.");
        await AssertSourceModelAsync(ftsUpgradePath, "버전 4");
    }

    var legacyPath = Path.Combine(testRoot, "legacy", "findhistory.db");
    Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
    var legacyOpenedAt = new DateTimeOffset(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);
    await using (var legacyConnection = new Microsoft.Data.Sqlite.SqliteConnection(
                     $"Data Source={legacyPath};Pooling=False"))
    {
        await legacyConnection.OpenAsync();
        await using var legacyCommand = legacyConnection.CreateCommand();
        legacyCommand.CommandText = """
            CREATE TABLE recent_items (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                target_path         TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name        TEXT NOT NULL,
                extension           TEXT NOT NULL,
                item_kind           TEXT NOT NULL,
                source_link_path    TEXT NOT NULL,
                first_seen_utc      TEXT NOT NULL,
                last_seen_utc       TEXT NOT NULL,
                last_link_write_utc TEXT NOT NULL,
                open_count          INTEGER NOT NULL DEFAULT 1,
                exists_flag         INTEGER NOT NULL DEFAULT 1
            );
            INSERT INTO recent_items (
                target_path, display_name, extension, item_kind, source_link_path,
                first_seen_utc, last_seen_utc, last_link_write_utc, open_count, exists_flag)
            VALUES ($path, 'legacy.txt', 'TXT', '파일', $link, $opened, $opened, $opened, 4, 0);
            """;
        legacyCommand.Parameters.AddWithValue("$path", Path.Combine(testRoot, "legacy.txt"));
        legacyCommand.Parameters.AddWithValue("$link", Path.Combine(testRoot, "legacy.lnk"));
        legacyCommand.Parameters.AddWithValue("$opened", legacyOpenedAt.UtcDateTime.ToString("O"));
        await legacyCommand.ExecuteNonQueryAsync();
    }

    using (var legacyDatabase = new RecentDatabase(legacyPath))
    {
        await legacyDatabase.InitializeAsync();
        await legacyDatabase.InitializeAsync();
        var legacyRange = new HistoryDateRange(
            legacyOpenedAt.AddHours(-1), legacyOpenedAt.AddHours(1), "기존 기록");
        var legacySnapshot = await legacyDatabase.SearchWithStatsAsync("legacy", legacyRange);
        Assert(legacySnapshot.Items.Count == 1 && legacySnapshot.Items[0].OpenCount == 1,
            "기존 DB의 마지막 기록을 날짜 이벤트로 이관하지 못했거나 중복 이관했습니다.");
        Assert(legacySnapshot.Items[0].IsEstimatedHistory,
            "기존 DB에서 복원한 날짜가 추정 기록으로 표시되지 않았습니다.");
        Assert(legacySnapshot.Items[0].Confidence == RecordConfidence.Estimated,
            "기존 DB에서 복원한 항목이 추정 신뢰도로 표시되지 않았습니다.");
        var legacyDiagnostics = await legacyDatabase.GetDiagnosticsAsync();
        Assert(legacyDiagnostics.EstimatedEvents == 1,
            "기존 DB에서 이관한 추정 이벤트가 진단 통계에 반영되지 않았습니다.");
        var legacyActivity = await legacyDatabase.GetDailyActivityAsync(
            HistoryDateRangeFactory.CreateLocalCalendarRange(
                new DateTime(2026, 8, 15), new DateTime(2026, 8, 16), "기존 활동",
                TimeZoneInfo.Utc),
            TimeZoneInfo.Utc);
        Assert(legacyActivity.Count == 1 && legacyActivity[0].ContainsEstimated,
            "이관된 추정 이벤트가 날짜별 활동 집계에 표시되지 않았습니다.");
        Assert((await legacyDatabase.GetStatsAsync()).TotalOpenCount == 4,
            "이관 시 저장된 전체 열기 횟수가 보존되지 않았습니다.");
        Assert((await legacyDatabase.GetDiagnosticsAsync()).EstimatedEvents == 1,
            "DB를 다시 초기화할 때 추정 이벤트가 중복 생성되었습니다.");
        await legacyDatabase.UpsertAsync(new RecentItemCandidate(
            Path.Combine(testRoot, "legacy.txt"), "legacy.txt", "TXT", "파일",
            Path.Combine(testRoot, "legacy.lnk"), legacyOpenedAt, false));
        var confirmedLegacyDiagnostics = await legacyDatabase.GetDiagnosticsAsync();
        Assert(confirmedLegacyDiagnostics.StoredEvents == 1 &&
               confirmedLegacyDiagnostics.EstimatedEvents == 0,
            "추정 이벤트가 실제 감시 이벤트로 확인될 때 진단 카운터가 갱신되지 않았습니다.");
        var confirmedLegacyItem = (await legacyDatabase.SearchAsync("legacy", null)).Single();
        Assert(confirmedLegacyItem.Confidence == RecordConfidence.Exact,
            "실제 이벤트가 확인된 뒤 항목 신뢰도가 정확으로 승격되지 않았습니다.");
        await using var schemaConnection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={legacyPath};Pooling=False");
        await schemaConnection.OpenAsync();
        await using var schemaCommand = schemaConnection.CreateCommand();
        schemaCommand.CommandText = "PRAGMA user_version;";
        Assert(Convert.ToInt32(await schemaCommand.ExecuteScalarAsync()) == 7,
            "완료된 스키마 이관 버전이 기록되지 않았습니다.");
        schemaCommand.CommandText =
            "SELECT sql FROM sqlite_master WHERE type='trigger' AND name='recent_items_fts_au';";
        await using var schemaReader = await schemaCommand.ExecuteReaderAsync();
        Assert(await schemaReader.ReadAsync(), "FTS 갱신 트리거를 찾을 수 없습니다.");
        var ftsUpdateTrigger = schemaReader.IsDBNull(0) ? string.Empty : schemaReader.GetString(0);
        Assert(ftsUpdateTrigger.Contains("UPDATE OF display_name, target_path", StringComparison.OrdinalIgnoreCase) &&
               ftsUpdateTrigger.Contains("WHEN old.display_name <> new.display_name", StringComparison.OrdinalIgnoreCase),
            "기존 FTS 갱신 트리거가 변경 필드 조건으로 교체되지 않았습니다.");
        await AssertSourceModelAsync(legacyPath, "버전 0");
        Assert((await legacyDatabase.SearchAsync("legacy", null)).Count == 1,
            "버전 0 DB 이관 후 FTS 검색이 동작하지 않습니다.");
    }

    var recentFolder = Path.Combine(testRoot, "recent-folder");
    Directory.CreateDirectory(recentFolder);
    await File.WriteAllTextAsync(Path.Combine(recentFolder, "initial-shortcut.url"),
        "[InternetShortcut]\nURL=https://example.com/initial\n");
    using var monitorDatabase = new RecentDatabase(Path.Combine(testRoot, "monitor", "findhistory.db"));
    await monitorDatabase.InitializeAsync();
    await using (var monitor = new RecentItemsMonitor(monitorDatabase, new ShortcutResolver(), recentFolder,
                     additionalSourceCollector: new FixedHistorySourceCollector([])))
    {
        await monitor.StartAsync();
        Assert((await monitorDatabase.SearchAsync("initial-shortcut", null)).Count == 1,
            "감시 시작 시 기존 바로가기를 수집하지 못했습니다.");
        var monitoredItem = (await monitorDatabase.SearchAsync("initial-shortcut", null)).Single();
        Assert(monitoredItem.Source == CollectionSource.Recent &&
               monitoredItem.Confidence == RecordConfidence.Exact,
            "실시간 감시 항목이 최근 항목·정확 신뢰도로 저장되지 않았습니다.");
        var startupDiagnostics = monitor.GetDiagnosticsSnapshot();
        Assert(startupDiagnostics.IsStarted && startupDiagnostics.IsWatcherActive,
            "감시기 진단 상태가 실행 중으로 표시되지 않습니다.");
        Assert(startupDiagnostics.LastScanCompletedUtc is not null &&
               startupDiagnostics.LastScanItemCount == 1 &&
               startupDiagnostics.LastScanDuration is not null,
            "초기 전체 스캔 진단 정보가 기록되지 않았습니다.");

        await File.WriteAllTextAsync(Path.Combine(recentFolder, "live-shortcut.url"),
            "[InternetShortcut]\nURL=https://example.com/live\n");
        await WaitUntilAsync(
            async () => (await monitorDatabase.SearchAsync("live-shortcut", null)).Count == 1,
            TimeSpan.FromSeconds(5));
        var liveDiagnostics = monitor.GetDiagnosticsSnapshot();
        Assert(liveDiagnostics.SessionCaptureCount >= 1 && liveDiagnostics.LastCaptureUtc is not null,
            "실시간 기록이 감시기 진단 통계에 반영되지 않았습니다.");

        await monitor.StopAsync();
        var stoppedDiagnostics = monitor.GetDiagnosticsSnapshot();
        Assert(stoppedDiagnostics.IsStopping && !stoppedDiagnostics.IsWatcherActive,
            "감시기 종료 상태가 진단 정보에 반영되지 않았습니다.");
    }

    var jumpTargetRoot = Path.Combine(testRoot, "jump-list-targets");
    var jumpFileTarget = Path.Combine(jumpTargetRoot, "video.mp4");
    var jumpEnvTarget = Path.GetFullPath(Environment.ExpandEnvironmentVariables(
        Path.Combine("%TEMP%", "findhistory-env-source.txt")));
    var newerJumpTime = new DateTimeOffset(2026, 9, 3, 10, 0, 0, TimeSpan.Zero);
    var olderJumpTime = newerJumpTime.AddHours(-2);
    var jumpScan = new JumpListScanResult(
    [
        new JumpListFileResult(
            "0123456789abcdef.automaticDestinations-ms",
            JumpListSource.Automatic,
            [
                JumpEntry(jumpFileTarget, lastModified: olderJumpTime, accessCount: 9),
                JumpEntry(jumpFileTarget, lastModified: newerJumpTime, accessCount: 3),
                JumpEntry(jumpFileTarget, lastModified: newerJumpTime, accessCount: 7),
                JumpEntry("https://example.com/not-a-file", targetSource: "idlist-uri",
                    uri: "https://example.com/not-a-file"),
                JumpEntry(Path.Combine("Documents", "relative.txt"), targetSource: "idlist-relative"),
                JumpEntry("relative-only.txt"),
                JumpEntry(Path.Combine(jumpTargetRoot, "setup.exe")),
                JumpEntry(null, env: Path.Combine("%TEMP%", "findhistory-env-source.txt"),
                    lastModified: newerJumpTime),
                JumpEntry(Path.Combine(jumpTargetRoot, "old-only.txt"), lastModified: null, linkWrite: null)
            ],
            [])
        {
            FilePath = Path.Combine(testRoot, "JumpLists", "0123456789abcdef.automaticDestinations-ms"),
            ApplicationName = "Fixture App",
            ApplicationSource = "catalog"
        }
    ]);
    var jumpCollected = JumpListSourceCollector.CollectFrom(jumpScan, _ => null);
    Assert(jumpCollected.Count == 2,
        "Jump List 수집기가 URI·상대 경로·프로그램·시각 없는 항목을 걸러내지 못했습니다.");
    var collectedJumpFile = jumpCollected.Single(item => item.TargetPath == jumpFileTarget);
    Assert(collectedJumpFile.Source == CollectionSource.JumpList &&
           collectedJumpFile.Confidence == RecordConfidence.Estimated &&
           collectedJumpFile.LinkWriteTime == newerJumpTime &&
           collectedJumpFile.AppId == "0123456789abcdef" &&
           collectedJumpFile.ApplicationName == "Fixture App" &&
           collectedJumpFile.ApplicationSource == "catalog" &&
           collectedJumpFile.EstimatedAccessCount == 9 &&
           collectedJumpFile.Exists,
        "Jump List 파일 항목의 수집원·신뢰도·최신 시각·앱 정보가 올바르지 않습니다.");
    Assert(jumpCollected.Single(item => item.TargetPath == jumpEnvTarget).TargetPath == jumpEnvTarget,
        "Jump List 환경 변수 대상 경로를 절대 경로로 확장하지 못했습니다.");
    Assert(jumpCollected.All(item => !item.TargetPath.Contains("example.com", StringComparison.OrdinalIgnoreCase) &&
                                     !item.TargetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)),
        "Jump List URI 또는 프로그램 대상이 파일 기록으로 포함되었습니다.");
    Assert(JumpListSourceCollector.CollectFrom(jumpScan, _ => false).All(item => !item.Exists),
        "Jump List 수집기가 확인된 누락 상태를 무시했습니다.");

    var jumpUriScan = new JumpListScanResult(
    [
        new JumpListFileResult(
            "fedcba9876543210.automaticDestinations-ms",
            JumpListSource.Automatic,
            [
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "HTTPS://EXAMPLE.COM/a%20b/page?token=private#section",
                    lastModified: newerJumpTime, accessCount: 9),
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "https://EXAMPLE.COM/a%20b/page?token=private#section",
                    lastModified: olderJumpTime, accessCount: 4),
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "ms-gamingoverlay://not-web", lastModified: newerJumpTime),
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "ftp://example.com/not-http", lastModified: newerJumpTime),
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "https://user:password@example.com/secret", lastModified: newerJumpTime),
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "file:///C:/secret.txt", lastModified: newerJumpTime),
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "https://example.com/no-time"),
                JumpEntry(null, targetSource: "idlist-uri",
                    uri: "http://example.com", lastModified: olderJumpTime)
            ],
            [])
        {
            FilePath = Path.Combine(testRoot, "JumpLists", "fedcba9876543210.automaticDestinations-ms"),
            ApplicationName = "Fixture Browser",
            ApplicationSource = "catalog"
        }
    ]);
    var jumpUriCollected = JumpListSourceCollector.CollectUriFrom(jumpUriScan);
    Assert(jumpUriCollected.Count == 2,
        "Jump List URI 수집기가 HTTP(S) 대상만 남기지 못했습니다.");
    var collectedWebUri = jumpUriCollected.Single(item => item.TargetPath.Contains("a%20b", StringComparison.Ordinal));
    Assert(collectedWebUri is
           {
               Source: CollectionSource.Uri,
               Confidence: RecordConfidence.Estimated,
               ItemKind: "웹",
               Extension: "",
               DisplayName: "example.com/a b/page",
               RecordsOpenEvent: false,
               Exists: true,
               AppId: "fedcba9876543210",
               ApplicationName: "Fixture Browser",
               ApplicationSource: "catalog",
               EstimatedAccessCount: 9
           } &&
           collectedWebUri.LinkWriteTime == newerJumpTime &&
           collectedWebUri.TargetPath == "https://example.com/a%20b/page?token=private#section" &&
           collectedWebUri.SourceLinkPath.EndsWith(
               "fedcba9876543210.automaticDestinations-ms", StringComparison.Ordinal),
        "Jump List 웹 URI 항목의 수집원·표시 정보·정규화가 올바르지 않습니다.");
    Assert(jumpUriCollected.Single(item => item.TargetPath == "http://example.com/") is
           { DisplayName: "example.com", EstimatedAccessCount: 1 },
        "Jump List 웹 URI의 빈 경로·기본 접근 횟수를 정규화하지 못했습니다.");
    Assert(jumpUriCollected.All(item =>
            !item.TargetPath.Contains("ms-gamingoverlay", StringComparison.OrdinalIgnoreCase) &&
            !item.TargetPath.Contains("ftp://", StringComparison.OrdinalIgnoreCase) &&
            !item.TargetPath.Contains("user:password", StringComparison.OrdinalIgnoreCase) &&
            !item.TargetPath.Contains("secret.txt", StringComparison.OrdinalIgnoreCase) &&
            !item.TargetPath.Contains("no-time", StringComparison.OrdinalIgnoreCase)),
        "Jump List URI 수집기가 앱 프로토콜·자격 증명·파일 URI·시각 없는 항목을 포함했습니다.");
    Assert(WebUriRules.IsWebAddress("https://example.com") &&
           !WebUriRules.IsWebAddress("ms-gamingoverlay://not-web") &&
           !WebUriRules.IsWebAddress("file:///C:/secret.txt") &&
           !WebUriRules.IsWebAddress("https://example.com/" + new string('a', WebUriRules.MaximumLength)),
        "웹 URI 판별이 앱 프로토콜·파일 URI·길이 제한을 적용하지 못했습니다.");
    var longWebDisplayName = WebUriRules.GetDisplayName(
        new Uri("https://example.com/" + new string('a', WebUriRules.MaximumDisplayLength * 2)));
    Assert(longWebDisplayName.Length == WebUriRules.MaximumDisplayLength &&
           longWebDisplayName.EndsWith('…'),
        "웹 URI 표시 이름의 길이 제한이 적용되지 않았습니다.");

    var openSaveRegistryRoot = $@"Software\FindHistory\SmokeTests\{Guid.NewGuid():N}";
    var openSaveRegistryPath = openSaveRegistryRoot + @"\OpenSavePidlMRU";
    var openSaveFolder = Path.Combine(testRoot, "opensave");
    Directory.CreateDirectory(openSaveFolder);
    var openSaveReport = Path.Combine(openSaveFolder, "report.pdf");
    var openSaveMissing = Path.Combine(openSaveFolder, "missing.pdf");
    var openSaveBaseTime = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
    try
    {
        using (var openSaveRoot = Registry.CurrentUser.CreateSubKey(openSaveRegistryPath, true))
        {
            Assert(openSaveRoot is not null, "OpenSave MRU 테스트 레지스트리 키를 만들지 못했습니다.");
            using (var pdfBucket = openSaveRoot!.CreateSubKey("pdf"))
            {
                pdfBucket!.SetValue("0", new byte[] { 1 }, RegistryValueKind.Binary);
                pdfBucket.SetValue("1", new byte[] { 2 }, RegistryValueKind.Binary);
                pdfBucket.SetValue("2", new byte[] { 9 }, RegistryValueKind.Binary);
                pdfBucket.SetValue("MRUListEx",
                    new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF },
                    RegistryValueKind.Binary);
            }

            using var txtBucket = openSaveRoot.CreateSubKey("txt");
            txtBucket!.SetValue("0", new byte[] { 1 }, RegistryValueKind.Binary);
            txtBucket.SetValue("1", new byte[] { 3 }, RegistryValueKind.Binary);
        }

        Func<byte[], string?> resolveOpenSavePidl = value => value.Length == 0
            ? null
            : value[0] switch
            {
                1 => openSaveReport,
                2 => openSaveMissing,
                3 => Path.GetPathRoot(testRoot),
                _ => null
            };
        var openSaveCollector = new OpenSaveMruSourceCollector(
            openSaveRegistryPath,
            path => path == openSaveMissing ? false : null,
            resolveOpenSavePidl,
            key => key.Name.EndsWith(@"\txt", StringComparison.OrdinalIgnoreCase)
                ? openSaveBaseTime.AddHours(2)
                : openSaveBaseTime);
        var openSaveCollected = openSaveCollector.Collect();
        Assert(openSaveCollected.Count == 2,
            "OpenSave MRU 수집기가 경로 중복·해석 실패·드라이브 루트를 정리하지 못했습니다.");
        var reportCandidate = openSaveCollected.Single(item => item.TargetPath == openSaveReport);
        Assert(reportCandidate is
               {
                   Source: CollectionSource.OpenSave,
                   Confidence: RecordConfidence.Estimated,
                   EstimatedAccessCount: 1,
                   RecordsOpenEvent: false,
                   Exists: true,
                   DisplayName: "report.pdf",
                   Extension: "PDF",
                   ItemKind: "파일"
               } &&
               reportCandidate.LinkWriteTime == openSaveBaseTime.AddHours(2) &&
               reportCandidate.SourceLinkPath.EndsWith(@"\txt", StringComparison.OrdinalIgnoreCase),
            "OpenSave MRU 항목의 수집원·시각·표시 정보가 올바르지 않습니다.");
        Assert(openSaveCollected.Single(item => item.TargetPath == openSaveMissing) is { Exists: false },
            "OpenSave MRU 수집기가 확인된 누락 상태를 무시했습니다.");
    }
    finally
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(openSaveRegistryRoot, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // A test-only registry key must not mask the assertion result.
        }
    }

    var lastVisitedRegistryRoot = $@"Software\FindHistory\SmokeTests\{Guid.NewGuid():N}";
    var lastVisitedRegistryPath = lastVisitedRegistryRoot + @"\LastVisitedPidlMRU";
    var lastVisitedBaseTime = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
    var lastVisitedFolderA = Path.Combine(testRoot, "lastvisited", "Folder A");
    var lastVisitedFolderB = Path.Combine(testRoot, "lastvisited", "Folder B");
    static byte[] LastVisitedValue(string executableName, byte marker) =>
        Encoding.Unicode.GetBytes(executableName + "\0").Concat(new[] { marker }).ToArray();
    try
    {
        using (var lastVisitedRoot = Registry.CurrentUser.CreateSubKey(lastVisitedRegistryPath, true))
        {
            Assert(lastVisitedRoot is not null,
                "LastVisited MRU 테스트 레지스트리 키를 만들지 못했습니다.");
            lastVisitedRoot!.SetValue("0", LastVisitedValue("app one.exe", 5),
                RegistryValueKind.Binary);
            lastVisitedRoot.SetValue("1", LastVisitedValue("apptwo.exe", 6),
                RegistryValueKind.Binary);
            lastVisitedRoot.SetValue("2", LastVisitedValue("third.exe", 5),
                RegistryValueKind.Binary);
            lastVisitedRoot.SetValue("3", Encoding.Unicode.GetBytes("broken-without-null"),
                RegistryValueKind.Binary);
            lastVisitedRoot.SetValue("MRUListEx",
                new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF },
                RegistryValueKind.Binary);
        }

        Func<byte[], string?> resolveLastVisitedPidl = value => value.Length == 0
            ? null
            : value[0] switch
            {
                5 => lastVisitedFolderA,
                6 => lastVisitedFolderB,
                _ => null
            };
        var lastVisitedCollector = new LastVisitedMruSourceCollector(
            lastVisitedRegistryPath,
            path => path == lastVisitedFolderB ? false : null,
            resolveLastVisitedPidl,
            _ => lastVisitedBaseTime);
        var lastVisitedCollected = lastVisitedCollector.Collect();
        Assert(lastVisitedCollected.Count == 2,
            "LastVisited MRU 수집기가 중복 폴더·잘못된 값을 정리하지 못했습니다.");
        var folderACandidate = lastVisitedCollected.Single(item => item.TargetPath == lastVisitedFolderA);
        Assert(folderACandidate is
               {
                   Source: CollectionSource.LastVisited,
                   Confidence: RecordConfidence.Estimated,
                   EstimatedAccessCount: 1,
                   RecordsOpenEvent: false,
                   Exists: true,
                   ApplicationName: "app one",
                   ApplicationSource: "executable",
                   ItemKind: "폴더",
                   Extension: ""
               } &&
               folderACandidate.LinkWriteTime == lastVisitedBaseTime &&
               folderACandidate.DisplayName == "Folder A",
            "LastVisited MRU 폴더의 수집원·앱·시각·표시 정보가 올바르지 않습니다.");
        Assert(lastVisitedCollected.Single(item => item.TargetPath == lastVisitedFolderB) is
               { Exists: false, ApplicationName: "apptwo" },
            "LastVisited MRU 누락 상태 또는 앱 이름이 올바르지 않습니다.");
    }
    finally
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(lastVisitedRegistryRoot,
                throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // A test-only registry key must not mask the assertion result.
        }
    }

    var editorRoot = Path.Combine(testRoot, "editor-recent");
    Directory.CreateDirectory(editorRoot);
    var editorFolder = Path.Combine(editorRoot, "Project A");
    Directory.CreateDirectory(editorFolder);
    var editorMissing = Path.Combine(editorRoot, "Missing Folder");
    var editorNotes = Path.Combine(editorRoot, "notes.md");
    await File.WriteAllTextAsync(editorNotes, "sample");
    var editorWorkspace = Path.Combine(editorRoot, "team.code-workspace");
    await File.WriteAllTextAsync(editorWorkspace, "{}");
    var editorOther = Path.Combine(editorRoot, "Other Project");
    Directory.CreateDirectory(editorOther);
    var editorDatabase = Path.Combine(editorRoot, "Cursor", "state.vscdb");
    var editorNewerDatabase = Path.Combine(editorRoot, "Code", "state.vscdb");
    var editorBrokenDatabase = Path.Combine(editorRoot, "Broken", "state.vscdb");
    var editorBaseTime = new DateTimeOffset(2026, 12, 10, 7, 0, 0, TimeSpan.Zero);
    CreateEditorStateDatabase(editorDatabase, JsonSerializer.Serialize(new
    {
        entries = new object[]
        {
            new { folderUri = ToEditorFileUri(editorFolder) },
            new { fileUri = ToEditorFileUri(editorNotes) },
            new { folderUri = ToEditorFileUri(editorMissing) },
            new { folderUri = "vscode-remote://ssh-remote+host/home/project" },
            new { fileUri = "https://example.com/not-a-file" },
            new { folderUri = ToEditorFileUri(editorFolder) },
            new { workspace = new { id = "workspace-id", configPath = ToEditorFileUri(editorWorkspace) } },
            new { folderUri = ToEditorFileUri(editorFolder), remoteAuthority = "ssh-remote+host" },
            new { folderUri = 42 }
        }
    }));
    CreateEditorStateDatabase(editorNewerDatabase, JsonSerializer.Serialize(new
    {
        entries = new object[]
        {
            new { folderUri = ToEditorFileUri(editorFolder) },
            new { folderUri = ToVsCodeFileUri(editorOther) }
        }
    }));
    CreateEditorStateDatabase(editorBrokenDatabase, "not-json");
    var editorCollector = new EditorRecentSourceCollector(
    [
        new EditorRecentProduct(editorDatabase, "Cursor"),
        new EditorRecentProduct(editorNewerDatabase, "Visual Studio Code")
    ],
        path => path == editorMissing ? false : null,
        path => path == editorDatabase ? editorBaseTime : editorBaseTime.AddMinutes(5));
    var editorCollected = editorCollector.Collect();
    Assert(editorCollected.Count == 5,
        "편집기 최근 항목 수집기가 중복·원격·비파일 값을 정리하지 못했습니다.");
    var editorFolderCandidate = editorCollected.Single(item => item.TargetPath == editorFolder);
    Assert(editorFolderCandidate is
           {
               Source: CollectionSource.Editor,
               Confidence: RecordConfidence.Estimated,
               EstimatedAccessCount: 1,
               RecordsOpenEvent: false,
               Exists: true,
               ApplicationName: "Visual Studio Code",
               ApplicationSource: "editor",
               ItemKind: "폴더",
               Extension: "",
               DisplayName: "Project A"
           } &&
           editorFolderCandidate.LinkWriteTime == editorBaseTime.AddMinutes(5) &&
           editorFolderCandidate.SourceLinkPath == editorNewerDatabase,
        "편집기 폴더의 수집원·앱·시각·표시 정보가 올바르지 않습니다.");
    Assert(editorCollected.Single(item => item.TargetPath == editorNotes) is
           {
               ApplicationName: "Cursor",
               ItemKind: "파일",
               Extension: "MD"
           } editorNotesCandidate &&
           editorNotesCandidate.LinkWriteTime == editorBaseTime,
        "편집기 파일 항목의 앱·종류·확장자가 올바르지 않습니다.");
    Assert(editorCollected.Single(item => item.TargetPath == editorMissing) is
           { Exists: false, ApplicationName: "Cursor" },
        "편집기 최근 항목의 누락 상태가 올바르지 않습니다.");
    Assert(editorCollected.Single(item => item.TargetPath == editorWorkspace) is
           { ItemKind: "파일", Extension: "CODE-WORKSPACE" },
        "편집기 작업 영역 파일을 일반 파일 항목으로 수집하지 못했습니다.");
    Assert(editorCollected.Single(item => item.TargetPath == editorOther).ApplicationName ==
           "Visual Studio Code" &&
           editorCollected.All(item =>
               !item.TargetPath.Contains("ssh-remote", StringComparison.OrdinalIgnoreCase) &&
               !item.TargetPath.Contains("example.com", StringComparison.OrdinalIgnoreCase)),
        "편집기 원격·URL 항목이 파일 기록으로 포함되었습니다.");
    var brokenEditorCollector = new EditorRecentSourceCollector(
        [new EditorRecentProduct(editorBrokenDatabase, "Broken Editor")],
        _ => null,
        _ => editorBaseTime);
    Assert(brokenEditorCollector.Collect().Count == 0,
        "손상된 편집기 상태 DB가 예외 대신 빈 결과로 처리되지 않았습니다.");

    var registryWatchRoot = $@"Software\FindHistory\SmokeTests\{Guid.NewGuid():N}";
    try
    {
        using (var seed = Registry.CurrentUser.CreateSubKey(registryWatchRoot, true))
        {
            Assert(seed is not null, "레지스트리 감시 테스트 키를 만들지 못했습니다.");
            seed!.SetValue("initial", 0, RegistryValueKind.DWord);
        }

        var registryChanged = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using (var registryWatcher = new RegistryChangeWatcher(registryWatchRoot))
        {
            registryWatcher.Changed += (_, _) => registryChanged.TrySetResult();
            registryWatcher.Start();
            await WaitUntilAsync(() => Task.FromResult(registryWatcher.IsActive),
                TimeSpan.FromSeconds(5));
            using (var key = Registry.CurrentUser.OpenSubKey(registryWatchRoot, writable: true))
            {
                Assert(key is not null,
                    "레지스트리 감시 테스트 키를 다시 열지 못했습니다.");
                key!.SetValue("probe", DateTime.UtcNow.Ticks, RegistryValueKind.QWord);
            }

            await registryChanged.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(registryWatcher.IsActive,
                "레지스트리 변경을 받은 감시기가 다시 대기 상태로 돌아가지 않았습니다.");
        }
    }
    finally
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(registryWatchRoot,
                throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // A test-only registry key must not mask the assertion result.
        }
    }

    var openSaveDatabasePath = Path.Combine(testRoot, "opensave-collector", "findhistory.db");
    await using (var openSaveDatabase = new RecentDatabase(openSaveDatabasePath))
    {
        await openSaveDatabase.InitializeAsync();
        var openSaveTime = openSaveBaseTime.AddMinutes(5);
        var openSaveCandidate = new RecentItemCandidate(
            openSaveReport,
            "report.pdf",
            "PDF",
            "파일",
            @"HKCU\Software\FindHistory\SmokeTests\OpenSavePidlMRU\pdf",
            openSaveTime,
            true,
            CollectionSource.OpenSave,
            RecordConfidence.Estimated,
            EstimatedAccessCount: 3,
            RecordsOpenEvent: false);
        await openSaveDatabase.UpsertAsync(openSaveCandidate);
        await openSaveDatabase.UpsertAsync(openSaveCandidate);
        var openSaveItem = (await openSaveDatabase.SearchAsync("report", null)).Single();
        Assert(openSaveItem is
               {
                   Source: CollectionSource.OpenSave,
                   Confidence: RecordConfidence.Estimated,
                   OpenCount: 3
               },
            "OpenSave 수집원의 추정 횟수·중복 스캔 병합이 올바르지 않습니다.");
        var openSaveFiltered = await openSaveDatabase.SearchWithStatsAsync(
            string.Empty, null,
            filters: new HistoryFilters(CollectionSource: CollectionSource.OpenSave));
        Assert(openSaveFiltered.Items.Count == 1 &&
               openSaveFiltered.Items[0].Source == CollectionSource.OpenSave,
            "OpenSave 수집원 필터가 저장된 항목을 찾지 못했습니다.");
        var openSaveSearch = await openSaveDatabase.SearchAsync("source:opensave", null);
        Assert(openSaveSearch.Count == 1 &&
               (await openSaveDatabase.SearchAsync("source:jumplist", null)).Count == 0,
            "source:opensave 구조화 검색이 저장된 항목과 일치하지 않습니다.");
        var openSaveDetails = await openSaveDatabase.GetItemSourceDetailsAsync(openSaveItem.Id);
        Assert(openSaveDetails is
               [{ Source: CollectionSource.OpenSave, OpenCount: 3, EstimatedOpenCount: 3,
                  Confidence: RecordConfidence.Estimated }],
            "OpenSave 수집원별 상세 집계가 올바르지 않습니다.");
        var openSaveActivity = await openSaveDatabase.GetDailyActivityAsync(
            new HistoryDateRange(openSaveTime.AddDays(-1), openSaveTime.AddDays(1), "opensave"));
        Assert(openSaveActivity.Sum(day => day.OpenCount) == 0,
            "항목별 시각이 없는 OpenSave 관측이 날짜별 열기 이벤트로 기록되었습니다.");
        var openSaveCsvPath = Path.Combine(testRoot, "opensave-export.csv");
        await openSaveDatabase.ExportToAsync(openSaveCsvPath, "csv");
        var openSaveCsv = await File.ReadAllTextAsync(openSaveCsvPath);
        Assert(openSaveCsv.Contains("\"opensave\",\"estimated\"", StringComparison.Ordinal),
            "OpenSave 수집원이 CSV 내보내기에 기록되지 않았습니다.");
        var openSaveSourceDiagnostics = (await openSaveDatabase.GetSourceDiagnosticsAsync()).Single();
        Assert(openSaveSourceDiagnostics is
               {
                   Source: CollectionSource.OpenSave,
                   ItemCount: 1,
                   EstimatedItems: 1,
                   OpenCount: 3,
                   EventCount: 0
               },
            "OpenSave 수집원 진단 통계가 개별 이벤트 없이 집계되지 않았습니다.");
    }

    var lastVisitedDatabasePath = Path.Combine(testRoot, "lastvisited-collector", "findhistory.db");
    await using (var lastVisitedDatabase = new RecentDatabase(lastVisitedDatabasePath))
    {
        await lastVisitedDatabase.InitializeAsync();
        var lastVisitedTime = lastVisitedBaseTime.AddMinutes(5);
        var lastVisitedTarget = Path.Combine(testRoot, "lastvisited-db", "Final Folder");
        var lastVisitedCandidate = new RecentItemCandidate(
            lastVisitedTarget,
            "Final Folder",
            string.Empty,
            "폴더",
            @"HKCU\Software\FindHistory\SmokeTests\LastVisitedPidlMRU",
            lastVisitedTime,
            false,
            CollectionSource.LastVisited,
            RecordConfidence.Estimated,
            ApplicationName: "appone",
            ApplicationSource: "executable",
            EstimatedAccessCount: 1,
            RecordsOpenEvent: false);
        await lastVisitedDatabase.UpsertAsync(lastVisitedCandidate);
        await lastVisitedDatabase.UpsertAsync(lastVisitedCandidate);
        var lastVisitedItem = (await lastVisitedDatabase.SearchAsync("Final Folder", null)).Single();
        Assert(lastVisitedItem is
               {
                   Source: CollectionSource.LastVisited,
                   Confidence: RecordConfidence.Estimated,
                   ItemKind: "폴더",
                   OpenCount: 1,
                   ApplicationName: "appone"
               },
            "LastVisited 폴더의 수집원·신뢰도·앱·횟수가 올바르지 않습니다.");
        var lastVisitedFiltered = await lastVisitedDatabase.SearchWithStatsAsync(
            string.Empty, null,
            filters: new HistoryFilters(CollectionSource: CollectionSource.LastVisited));
        Assert(lastVisitedFiltered.Items.Count == 1 &&
               lastVisitedFiltered.Items[0].Source == CollectionSource.LastVisited,
            "LastVisited 수집원 필터가 저장된 폴더를 찾지 못했습니다.");
        Assert((await lastVisitedDatabase.SearchAsync("source:lastvisited", null)).Count == 1 &&
               (await lastVisitedDatabase.SearchAsync("source:opensave", null)).Count == 0,
            "source:lastvisited 구조화 검색이 저장된 폴더와 일치하지 않습니다.");
        var lastVisitedDetails = await lastVisitedDatabase.GetItemSourceDetailsAsync(
            lastVisitedItem.Id);
        Assert(lastVisitedDetails is
               [{ Source: CollectionSource.LastVisited, OpenCount: 1, EstimatedOpenCount: 1,
                  ApplicationName: "appone", ApplicationSource: "executable" }],
            "LastVisited 수집원별 상세 집계가 올바르지 않습니다.");
        var lastVisitedActivity = await lastVisitedDatabase.GetDailyActivityAsync(
            new HistoryDateRange(lastVisitedTime.AddDays(-1), lastVisitedTime.AddDays(1),
                "lastvisited"));
        Assert(lastVisitedActivity.Sum(day => day.OpenCount) == 0,
            "항목별 시각이 없는 LastVisited 관측이 날짜별 열기 이벤트로 기록되었습니다.");
    }

    var editorSourceDatabasePath = Path.Combine(testRoot, "editor-source", "findhistory.db");
    await using (var editorSourceDatabase = new RecentDatabase(editorSourceDatabasePath))
    {
        await editorSourceDatabase.InitializeAsync();
        var editorObservedAt = editorBaseTime.AddHours(2);
        var editorTarget = Path.Combine(testRoot, "editor-source", "Projects", "Alpha");
        var editorCandidate = new RecentItemCandidate(
            editorTarget,
            "Alpha",
            string.Empty,
            "폴더",
            editorNewerDatabase,
            editorObservedAt,
            true,
            CollectionSource.Editor,
            RecordConfidence.Estimated,
            ApplicationName: "Visual Studio Code",
            ApplicationSource: "editor",
            EstimatedAccessCount: 1,
            RecordsOpenEvent: false);
        await editorSourceDatabase.UpsertAsync(editorCandidate);
        await editorSourceDatabase.UpsertAsync(editorCandidate);
        var storedEditorItem = (await editorSourceDatabase.SearchAsync("Alpha", null)).Single();
        Assert(storedEditorItem is
               {
                   Source: CollectionSource.Editor,
                   Confidence: RecordConfidence.Estimated,
                   ItemKind: "폴더",
                   OpenCount: 1,
                   ApplicationName: "Visual Studio Code"
               },
            "편집기 최근 항목의 수집원·신뢰도·횟수가 올바르지 않습니다.");
        var lastVisitedCandidate = editorCandidate with
        {
            Source = CollectionSource.LastVisited,
            LinkWriteTime = editorObservedAt.AddHours(1),
            ApplicationName = "word",
            ApplicationSource = "executable"
        };
        await editorSourceDatabase.UpsertAsync(lastVisitedCandidate);
        var mergedEditorItem = (await editorSourceDatabase.SearchAsync("Alpha", null)).Single();
        Assert(mergedEditorItem.Source == CollectionSource.Editor && mergedEditorItem.OpenCount == 2,
            "더 직접적인 편집기 수집원이 앱 마지막 폴더 관측에 덮어씌워졌습니다.");
        Assert((await editorSourceDatabase.SearchAsync("source:editor", null)).Count == 1 &&
               (await editorSourceDatabase.SearchAsync("source:lastvisited", null)).Count == 1,
            "source:editor 구조화 검색이 편집기 관측과 일치하지 않습니다.");
        var editorFiltered = await editorSourceDatabase.SearchWithStatsAsync(
            string.Empty, null,
            filters: new HistoryFilters(CollectionSource: CollectionSource.Editor));
        Assert(editorFiltered.Items.Count == 1 &&
               editorFiltered.Items[0].Source == CollectionSource.Editor,
            "편집기 수집원 필터가 저장된 항목을 찾지 못했습니다.");
        var editorDetails = await editorSourceDatabase.GetItemSourceDetailsAsync(
            mergedEditorItem.Id);
        Assert(editorDetails is
               [
                   { Source: CollectionSource.Editor, OpenCount: 1, EstimatedOpenCount: 1,
                     ApplicationName: "Visual Studio Code" },
                   { Source: CollectionSource.LastVisited, OpenCount: 1, EstimatedOpenCount: 1,
                     ApplicationName: "word" }
               ],
            "편집기 수집원별 상세 집계 또는 우선순위가 올바르지 않습니다.");
        var editorActivity = await editorSourceDatabase.GetDailyActivityAsync(
            new HistoryDateRange(editorObservedAt.AddDays(-1), editorObservedAt.AddDays(1),
                "editor"));
        Assert(editorActivity.Sum(day => day.OpenCount) == 0,
            "편집기 최근 항목 관측이 날짜별 열기 이벤트로 기록되었습니다.");
        var editorCsvPath = Path.Combine(testRoot, "editor-export.csv");
        await editorSourceDatabase.ExportToAsync(editorCsvPath, "csv");
        var editorCsv = await File.ReadAllTextAsync(editorCsvPath);
        Assert(editorCsv.Contains("\"editor\",\"estimated\"", StringComparison.Ordinal),
            "편집기 수집원이 CSV 내보내기에 기록되지 않았습니다.");
    }

    var uriSourceDatabasePath = Path.Combine(testRoot, "uri-source", "findhistory.db");
    await using (var uriSourceDatabase = new RecentDatabase(uriSourceDatabasePath))
    {
        await uriSourceDatabase.InitializeAsync();
        var uriObservedAt = newerJumpTime.AddHours(3);
        var uriTarget = "https://example.com/docs/page?token=local#section";
        var uriCandidate = new RecentItemCandidate(
            uriTarget,
            "example.com/docs/page",
            string.Empty,
            "웹",
            Path.Combine(testRoot, "JumpLists", "fedcba9876543210.automaticDestinations-ms"),
            uriObservedAt,
            true,
            CollectionSource.Uri,
            RecordConfidence.Estimated,
            "fedcba9876543210",
            "Fixture Browser",
            "catalog",
            3,
            RecordsOpenEvent: false);
        await uriSourceDatabase.UpsertAsync(uriCandidate);
        await uriSourceDatabase.UpsertAsync(uriCandidate);
        var storedUriItem = (await uriSourceDatabase.SearchAsync("example.com", null)).Single();
        Assert(storedUriItem is
               {
                   Source: CollectionSource.Uri,
                   Confidence: RecordConfidence.Estimated,
                   ItemKind: "웹",
                   OpenCount: 3,
                   Exists: true,
                   ApplicationName: "Fixture Browser"
               },
            "URI 수집원 항목의 종류·신뢰도·추정 횟수가 올바르지 않습니다.");
        Assert((await uriSourceDatabase.SearchAsync("source:uri", null)).Count == 1 &&
               (await uriSourceDatabase.SearchAsync("source:jumplist", null)).Count == 0 &&
               (await uriSourceDatabase.SearchAsync("source:recent", null)).Count == 0,
            "source:uri 구조화 검색이 URI 수집원 항목과 일치하지 않습니다.");
        var uriFiltered = await uriSourceDatabase.SearchWithStatsAsync(
            string.Empty, null,
            filters: new HistoryFilters(CollectionSource: CollectionSource.Uri));
        Assert(uriFiltered.Items.Count == 1 &&
               uriFiltered.Items[0].Source == CollectionSource.Uri,
            "URI 수집원 필터가 저장된 항목을 찾지 못했습니다.");
        var uriDetails = await uriSourceDatabase.GetItemSourceDetailsAsync(storedUriItem.Id);
        Assert(uriDetails is
               [
                   { Source: CollectionSource.Uri, OpenCount: 3, EstimatedOpenCount: 3,
                     ApplicationName: "Fixture Browser" }
               ],
            "URI 수집원별 상세 집계가 올바르지 않습니다.");
        var uriActivity = await uriSourceDatabase.GetDailyActivityAsync(
            new HistoryDateRange(uriObservedAt.AddDays(-1), uriObservedAt.AddDays(1), "uri"));
        Assert(uriActivity.Sum(day => day.OpenCount) == 0,
            "URI 관측이 날짜별 열기 이벤트로 기록되었습니다.");
        var uriDiagnostics = (await uriSourceDatabase.GetSourceDiagnosticsAsync())
            .Single(diagnostic => diagnostic.Source == CollectionSource.Uri);
        Assert(uriDiagnostics is
               { ItemCount: 1, EstimatedItems: 1, OpenCount: 3, EstimatedOpenCount: 3, EventCount: 0 },
            "URI 수집원 진단 통계가 올바르지 않습니다.");
        var uriCsvPath = Path.Combine(testRoot, "uri-export.csv");
        await uriSourceDatabase.ExportToAsync(uriCsvPath, "csv");
        var uriCsv = await File.ReadAllTextAsync(uriCsvPath);
        Assert(uriCsv.Contains("\"uri\",\"estimated\"", StringComparison.Ordinal) &&
               uriCsv.Contains(uriTarget, StringComparison.Ordinal),
            "URI 수집원 항목이 CSV 내보내기에 기록되지 않았습니다.");
    }

    var jumpCollectorDatabasePath = Path.Combine(testRoot, "jump-collector", "findhistory.db");
    await using (var jumpCollectorDatabase = new RecentDatabase(jumpCollectorDatabasePath))
    {
        await jumpCollectorDatabase.InitializeAsync();
        var fakeJumpCandidate = new RecentItemCandidate(
            Path.Combine(jumpTargetRoot, "from-fake.mp4"),
            "from-fake.mp4",
            "MP4",
            "파일",
            Path.Combine(testRoot, "JumpLists", "fake.automaticDestinations-ms"),
            newerJumpTime,
            true,
            CollectionSource.JumpList,
            RecordConfidence.Estimated);
        await using (var jumpMonitor = new RecentItemsMonitor(
                         jumpCollectorDatabase,
                         new ShortcutResolver(),
                         Path.Combine(testRoot, "empty-recent"),
                         additionalSourceCollector: new FixedHistorySourceCollector([fakeJumpCandidate])))
        {
            await jumpMonitor.StartAsync();
        }

        var storedJumpItem = (await jumpCollectorDatabase.SearchAsync("from-fake", null)).Single();
        Assert(storedJumpItem.Source == CollectionSource.JumpList &&
               storedJumpItem.Confidence == RecordConfidence.Estimated,
            "감시기가 추가 수집원의 Jump List 항목을 저장하지 못했습니다.");
    }

    var liveJumpRecent = Path.Combine(testRoot, "live-jump-recent");
    var liveJumpAutomatic = Path.Combine(liveJumpRecent, "AutomaticDestinations");
    Directory.CreateDirectory(liveJumpAutomatic);
    await using (var liveJumpDatabase = new RecentDatabase(
                     Path.Combine(testRoot, "live-jump-collector", "findhistory.db")))
    {
        await liveJumpDatabase.InitializeAsync();
        var countingCollector = new CountingHistorySourceCollector();
        await using (var liveJumpMonitor = new RecentItemsMonitor(
                         liveJumpDatabase,
                         new ShortcutResolver(),
                         liveJumpRecent,
                         additionalSourceCollector: countingCollector))
        {
            await liveJumpMonitor.StartAsync();
            var initialCollectCount = countingCollector.Count;
            Assert(initialCollectCount >= 1,
                "Jump List 감시 테스트의 초기 스캔이 추가 수집원을 호출하지 않았습니다.");
            await File.WriteAllBytesAsync(
                Path.Combine(liveJumpAutomatic, "fixture.automaticDestinations-ms"), [0]);
            await WaitUntilAsync(
                () => Task.FromResult(countingCollector.Count > initialCollectCount),
                TimeSpan.FromSeconds(5));
            Assert(countingCollector.Count > initialCollectCount,
                "Jump List 디렉터리 변경이 추가 전체 스캔을 트리거하지 않았습니다.");
        }
    }

    var liveShellRecent = Path.Combine(testRoot, "live-shell-recent");
    Directory.CreateDirectory(liveShellRecent);
    await using (var liveShellDatabase = new RecentDatabase(
                     Path.Combine(testRoot, "live-shell-collector", "findhistory.db")))
    {
        await liveShellDatabase.InitializeAsync();
        var fakeShellWatcher = new FakeRegistryChangeWatcher();
        var shellCollector = new CountingHistorySourceCollector();
        await using (var shellMonitor = new RecentItemsMonitor(
                         liveShellDatabase,
                         new ShortcutResolver(),
                         liveShellRecent,
                         additionalSourceCollector: shellCollector,
                         shellMruWatcher: fakeShellWatcher))
        {
            await shellMonitor.StartAsync();
            var initialShellCollectCount = shellCollector.Count;
            var baselineShellScan = shellMonitor.GetDiagnosticsSnapshot();
            Assert(fakeShellWatcher.IsStarted && fakeShellWatcher.IsActive &&
                   baselineShellScan.IsShellMruWatcherActive,
                "Shell MRU 감시기의 시작 상태가 진단 정보에 반영되지 않았습니다.");
            fakeShellWatcher.RaiseChanged();
            await WaitUntilAsync(
                () => Task.FromResult(
                    shellCollector.Count > initialShellCollectCount &&
                    shellMonitor.GetDiagnosticsSnapshot().LastScanCompletedUtc >
                    baselineShellScan.LastScanCompletedUtc),
                TimeSpan.FromSeconds(6));
            Assert(shellCollector.Count > initialShellCollectCount,
                "Shell MRU 변경이 추가 전체 스캔을 트리거하지 않았습니다.");
            await shellMonitor.StopAsync();
            Assert(fakeShellWatcher.IsDisposed && !fakeShellWatcher.IsActive &&
                   !shellMonitor.GetDiagnosticsSnapshot().IsShellMruWatcherActive,
                "Shell MRU 감시기가 종료 시 정리되지 않았습니다.");
        }
    }

    var liveEditorRoot = Path.Combine(testRoot, "live-editor");
    var liveEditorDatabase = Path.Combine(liveEditorRoot, "state.vscdb");
    var liveEditorFirst = Path.Combine(liveEditorRoot, "First Folder");
    var liveEditorSecond = Path.Combine(liveEditorRoot, "Second Folder");
    Directory.CreateDirectory(liveEditorFirst);
    Directory.CreateDirectory(liveEditorSecond);
    CreateEditorStateDatabase(liveEditorDatabase, JsonSerializer.Serialize(new
    {
        entries = new object[] { new { folderUri = ToEditorFileUri(liveEditorFirst) } }
    }));
    var liveEditorProduct = new EditorRecentProduct(liveEditorDatabase, "Live Editor");
    var liveEditorCollector = new EditorRecentSourceCollector(
        [liveEditorProduct],
        FileExistenceProbe.Check,
        path => new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
    var liveEditorRecent = Path.Combine(testRoot, "live-editor-recent");
    var liveEditorSettings = new AppSettingsService(Path.Combine(testRoot, "live-editor-settings.json"));
    Directory.CreateDirectory(liveEditorRecent);
    await using (var liveEditorDatabaseHandle = new RecentDatabase(
                     Path.Combine(testRoot, "live-editor-collector", "findhistory.db")))
    {
        await liveEditorDatabaseHandle.InitializeAsync();
        await using (var liveEditorMonitor = new RecentItemsMonitor(
                         liveEditorDatabaseHandle,
                         new ShortcutResolver(),
                         liveEditorRecent,
                         settings: liveEditorSettings,
                         additionalSourceCollector: liveEditorCollector,
                         editorRecentProducts: [liveEditorProduct]))
        {
            await liveEditorMonitor.StartAsync();
            var liveEditorBaseline = liveEditorMonitor.GetDiagnosticsSnapshot();
            Assert(liveEditorBaseline.IsEditorRecentWatcherActive &&
                   (await liveEditorDatabaseHandle.SearchAsync("First Folder", null)).Count == 1,
                "편집기 상태 DB 실시간 감시 시작 상태가 진단·초기 스캔에 반영되지 않았습니다.");
            liveEditorSettings.SetRecordingPaused(true);
            await liveEditorMonitor.RefreshConfigurationAsync();
            Assert(!liveEditorMonitor.GetDiagnosticsSnapshot().IsEditorRecentWatcherActive,
                "기록 일시정지 후 편집기 상태 DB 감시기가 비활성화되지 않았습니다.");
            liveEditorSettings.SetRecordingPaused(false);
            await liveEditorMonitor.RefreshConfigurationAsync();
            Assert(liveEditorMonitor.GetDiagnosticsSnapshot().IsEditorRecentWatcherActive,
                "기록 재개 후 편집기 상태 DB 감시기가 다시 활성화되지 않았습니다.");
            SetEditorStateDatabaseValue(liveEditorDatabase, JsonSerializer.Serialize(new
            {
                entries = new object[]
                {
                    new { folderUri = ToEditorFileUri(liveEditorFirst) },
                    new { folderUri = ToEditorFileUri(liveEditorSecond) }
                }
            }));
            await WaitUntilAsync(
                async () => (await liveEditorDatabaseHandle.SearchAsync("Second Folder", null)).Count == 1 &&
                            liveEditorMonitor.GetDiagnosticsSnapshot().LastScanCompletedUtc >
                            liveEditorBaseline.LastScanCompletedUtc,
                TimeSpan.FromSeconds(6));
            Assert((await liveEditorDatabaseHandle.SearchAsync("Second Folder", null)).Count == 1,
                "편집기 상태 DB 변경이 추가 전체 스캔을 트리거하지 않았습니다.");
            await liveEditorMonitor.StopAsync();
            Assert(!liveEditorMonitor.GetDiagnosticsSnapshot().IsEditorRecentWatcherActive,
                "편집기 상태 DB 감시기가 종료 시 정리되지 않았습니다.");
        }
    }

    var liveEditorWalRoot = Path.Combine(testRoot, "live-editor-wal");
    Directory.CreateDirectory(liveEditorWalRoot);
    var liveEditorWalProduct = new EditorRecentProduct(
        Path.Combine(liveEditorWalRoot, "state.vscdb"), "WAL Editor");
    var liveEditorWalCollector = new CountingHistorySourceCollector();
    await using (var liveEditorWalDatabase = new RecentDatabase(
                     Path.Combine(testRoot, "live-editor-wal-collector", "findhistory.db")))
    {
        await liveEditorWalDatabase.InitializeAsync();
        await using (var liveEditorWalMonitor = new RecentItemsMonitor(
                         liveEditorWalDatabase,
                         new ShortcutResolver(),
                         liveEditorRecent,
                         additionalSourceCollector: liveEditorWalCollector,
                         editorRecentProducts: [liveEditorWalProduct]))
        {
            await liveEditorWalMonitor.StartAsync();
            var initialEditorWalCollectCount = liveEditorWalCollector.Count;
            await File.WriteAllBytesAsync(
                Path.Combine(liveEditorWalRoot, "state.vscdb-wal"), [0]);
            await WaitUntilAsync(
                () => Task.FromResult(liveEditorWalCollector.Count > initialEditorWalCollectCount),
                TimeSpan.FromSeconds(6));
            Assert(liveEditorWalCollector.Count > initialEditorWalCollectCount,
                "편집기 상태 DB의 WAL 변경이 추가 전체 스캔을 트리거하지 않았습니다.");
        }
    }

    var privacyRecent = Path.Combine(testRoot, "privacy-recent");
    Directory.CreateDirectory(privacyRecent);
    var privateFolder = Path.Combine(testRoot, "private");
    var siblingFolder = privateFolder + "-other";
    var recordingSettingsPath = Path.Combine(testRoot, "recording-settings.json");
    var recordingSettings = new AppSettingsService(recordingSettingsPath);
    recordingSettings.SetExcludedFolders([privateFolder + "\\", privateFolder.ToUpperInvariant()]);
    Assert(recordingSettings.ExcludedFolders.Count == 1,
        "제외 폴더의 대소문자·끝 구분자를 정규화하지 않았습니다.");
    Assert(ExcludedFolderPathRules.IsExcluded(Path.Combine(privateFolder, "nested", "file.txt"),
               recordingSettings.ExcludedFolders) &&
           ExcludedFolderPathRules.IsExcluded(privateFolder, recordingSettings.ExcludedFolders) &&
           !ExcludedFolderPathRules.IsExcluded(Path.Combine(siblingFolder, "file.txt"), recordingSettings.ExcludedFolders),
        "제외 폴더의 하위 경로 또는 형제 폴더 경계 처리가 올바르지 않습니다.");
    await File.WriteAllTextAsync(Path.Combine(privacyRecent, "excluded.url"),
        "[InternetShortcut]\nURL=" + Path.Combine(privateFolder, "secret.txt") + "\n");
    await File.WriteAllTextAsync(Path.Combine(privacyRecent, "allowed.url"),
        "[InternetShortcut]\nURL=" + Path.Combine(siblingFolder, "allowed.txt") + "\n");
    await using (var privacyDatabase = new RecentDatabase(Path.Combine(testRoot, "privacy.db")))
    {
        await privacyDatabase.InitializeAsync();
        await using (var privacyMonitor = new RecentItemsMonitor(privacyDatabase, new ShortcutResolver(),
                         privacyRecent, logger, recordingSettings,
                         additionalSourceCollector: new FixedHistorySourceCollector([])))
        {
            await privacyMonitor.StartAsync();
            Assert((await privacyDatabase.GetStatsAsync()).UniqueItems == 1,
                "전체 스캔에 제외 폴더가 적용되지 않았습니다.");
            var liveExcludedShortcut = Path.Combine(privacyRecent, "live-excluded.url");
            await File.WriteAllTextAsync(liveExcludedShortcut,
                "[InternetShortcut]\nURL=" + Path.Combine(privateFolder, "nested", "live-secret.txt") + "\n");
            await privacyMonitor.ScanAsync();
            Assert((await privacyDatabase.SearchAsync("live-secret", null)).Count == 0,
                "실시간·전체 스캔에 하위 폴더 제외가 적용되지 않았습니다.");

            recordingSettings.SetRecordingPaused(true);
            await privacyMonitor.RefreshConfigurationAsync();
            Assert(privacyMonitor.IsRecordingPaused && privacyMonitor.GetDiagnosticsSnapshot().IsRecordingPaused &&
                   !privacyMonitor.GetDiagnosticsSnapshot().IsWatcherActive,
                "기록 일시정지가 감시기와 진단에 반영되지 않았습니다.");
            var pausedShortcut = Path.Combine(privacyRecent, "paused.url");
            await File.WriteAllTextAsync(pausedShortcut,
                "[InternetShortcut]\nURL=" + Path.Combine(siblingFolder, "paused.txt") + "\n");
            Assert(await privacyMonitor.ScanAsync() == 0 &&
                   (await privacyDatabase.SearchAsync("paused.txt", null)).Count == 0,
                "일시정지 중 전체 스캔이 새 기록을 저장했습니다.");
            await privacyMonitor.StopAsync();
        }
        var restartedRecordingSettings = new AppSettingsService(recordingSettingsPath);
        Assert(restartedRecordingSettings.RecordingPaused && restartedRecordingSettings.ExcludedFolders.Count == 1,
            "일시정지·제외 폴더 설정이 재시작 후 유지되지 않았습니다.");
        await using (var resumedMonitor = new RecentItemsMonitor(privacyDatabase, new ShortcutResolver(),
                         privacyRecent, logger, restartedRecordingSettings,
                         additionalSourceCollector: new FixedHistorySourceCollector([])))
        {
            await resumedMonitor.StartAsync();
            Assert(resumedMonitor.IsRecordingPaused && (await privacyDatabase.GetStatsAsync()).UniqueItems == 1,
                "일시정지 상태로 시작한 앱이 기존 바로가기를 수집했습니다.");
            restartedRecordingSettings.SetRecordingPaused(false);
            await resumedMonitor.RefreshConfigurationAsync();
            await resumedMonitor.ScanAsync();
            Assert((await privacyDatabase.SearchAsync("paused.txt", null)).Count == 0,
                "기록 재개가 일시정지 중 생성된 기록을 가져왔습니다.");
            var cutoff = restartedRecordingSettings.GetRecordingConfiguration().ResumeAfterUtc!.Value;
            var newShortcut = Path.Combine(privacyRecent, "after-resume.url");
            await File.WriteAllTextAsync(newShortcut,
                "[InternetShortcut]\nURL=" + Path.Combine(siblingFolder, "after-resume.txt") + "\n");
            File.SetLastWriteTimeUtc(newShortcut, cutoff.UtcDateTime.AddSeconds(1));
            await WaitUntilAsync(async () => (await privacyDatabase.SearchAsync("after-resume.txt", null)).Count == 1,
                TimeSpan.FromSeconds(5));
            Assert((await privacyDatabase.SearchAsync("allowed.txt", null)).Single().OpenCount == 1,
                "기록 재개가 기존 기록의 열기 횟수를 변경했습니다.");
            var newExcludedShortcut = Path.Combine(privacyRecent, "new-excluded.url");
            await File.WriteAllTextAsync(newExcludedShortcut,
                "[InternetShortcut]\nURL=" + Path.Combine(privateFolder, "new-excluded.txt") + "\n");
            File.SetLastWriteTimeUtc(newExcludedShortcut, cutoff.UtcDateTime.AddSeconds(2));
            await resumedMonitor.ScanAsync();
            Assert((await privacyDatabase.SearchAsync("new-excluded.txt", null)).Count == 0,
                "기록 재개 후 제외 폴더의 항목을 저장했습니다.");
            restartedRecordingSettings.SetExcludedFolders([]);
            await resumedMonitor.RefreshConfigurationAsync();
            await resumedMonitor.ScanAsync();
            Assert((await privacyDatabase.SearchAsync("new-excluded.txt", null)).Count == 1,
                "제외 해제 후 수집이 복구되지 않았습니다.");
            await resumedMonitor.StopAsync();
        }
        await using (var afterResumeRestart = new RecentItemsMonitor(privacyDatabase, new ShortcutResolver(),
                         privacyRecent, logger, new AppSettingsService(recordingSettingsPath),
                         additionalSourceCollector: new FixedHistorySourceCollector([])))
        {
            await afterResumeRestart.StartAsync();
            Assert((await privacyDatabase.SearchAsync("paused.txt", null)).Count == 0,
                "재시작 스캔이 과거 일시정지 기록을 가져왔습니다.");
        }
    }

    var settingsPath = Path.Combine(testRoot, "settings.json");
    var settings = new AppSettingsService(settingsPath);
    Assert(settings.Language == "ko", "새 설정의 기본 언어가 한국어가 아닙니다.");
    Assert(settings.Theme == "dark", "새 설정의 기본 테마가 다크가 아닙니다.");
    Assert(!settings.AutoBackupEnabled && settings.AutoBackupRetention == 7,
        "자동 백업은 기본으로 꺼져 있어야 합니다.");
    Assert(!settings.AutoRetentionEnabled && settings.AutoRetentionDays == 0 &&
           settings.AutoRetentionMaxItems == 0,
        "자동 보존은 기본으로 꺼져 있고 기간·개수 제한이 없어야 합니다.");
    Assert(!settings.FolderGroupingEnabled, "폴더 그룹화가 기본으로 켜져 있습니다.");
    settings.SetFolderGrouping(true);
    settings.SetAutoBackup(true, 3);
    settings.SetAutoRetention(true, 30, 5_000);
    settings.SetTheme("light");
    settings.SetDatabasePath(movedPath);
    settings.SetLanguage("en");
    var savedSearch = new SavedSearch(Guid.NewGuid(), "MP4 영상", "*.mp4", "mp4", null,
        Path.Combine(testRoot, "videos"), 7, null, false);
    Assert(settings.AddSavedSearch(savedSearch), "저장 검색을 추가하지 못했습니다.");
    var duplicateSearch = savedSearch with { Id = Guid.NewGuid(), Name = "  mp4 영상  " };
    await AssertThrowsAsync(() => Task.Run(() => settings.AddSavedSearch(duplicateSearch)),
        "대소문자와 앞뒤 공백을 무시한 저장 검색 중복을 거부하지 않았습니다.");
    var blankSearch = savedSearch with { Id = Guid.NewGuid(), Name = "   " };
    await AssertThrowsAsync(() => Task.Run(() => settings.AddSavedSearch(blankSearch)),
        "빈 저장 검색 이름을 거부하지 않았습니다.");
    var longNameSearch = savedSearch with
    {
        Id = Guid.NewGuid(),
        Name = new string('x', AppSettingsService.MaxSavedSearchNameLength + 1)
    };
    await AssertThrowsAsync(() => Task.Run(() => settings.AddSavedSearch(longNameSearch)),
        "최대 길이를 넘는 저장 검색 이름을 거부하지 않았습니다.");
    Assert(settings.SavedSearches.Count == 1,
        "잘못된 저장 검색 검증이 설정 목록을 변경했습니다.");
    var reloadedSettings = new AppSettingsService(settingsPath);
    Assert(string.Equals(reloadedSettings.DatabasePath, movedPath, StringComparison.OrdinalIgnoreCase),
        "DB 위치 설정이 저장되지 않았습니다.");
    Assert(reloadedSettings.Language == "en" && reloadedSettings.Theme == "light",
        "앱 언어 또는 테마 설정이 저장되지 않았습니다.");
    Assert(reloadedSettings.FolderGroupingEnabled, "폴더별 보기 설정이 저장되지 않았습니다.");
    Assert(reloadedSettings.AutoBackupEnabled && reloadedSettings.AutoBackupRetention == 3,
        "자동 백업 설정이 저장되지 않았습니다.");
    Assert(reloadedSettings.AutoRetentionEnabled && reloadedSettings.AutoRetentionDays == 30 &&
           reloadedSettings.AutoRetentionMaxItems == 5_000,
        "자동 보존 설정이 저장되지 않았습니다.");
    await AssertThrowsAsync(() => Task.Run(() => settings.SetAutoBackup(true, 0)),
        "잘못된 자동 백업 보관 개수를 거부하지 않았습니다.");
    await AssertThrowsAsync(() => Task.Run(() => settings.SetAutoRetention(true, 0, 0)),
        "제한 없는 자동 보존 사용을 거부하지 않았습니다.");
    await AssertThrowsAsync(() => Task.Run(() => settings.SetAutoRetention(true, -1, 0)),
        "음수 자동 보존 기간을 거부하지 않았습니다.");
    await AssertThrowsAsync(
        () => Task.Run(() => settings.SetAutoRetention(true, 0, AppSettingsService.MaxAutoRetentionItems + 1)),
        "최대 자동 보존 항목 수를 넘는 값을 거부하지 않았습니다.");
    Assert(settings.AutoRetentionEnabled && settings.AutoRetentionDays == 30 &&
           settings.AutoRetentionMaxItems == 5_000,
        "잘못된 자동 보존 설정 시도가 기존 값을 변경했습니다.");
    var sanitizedRetentionPath = Path.Combine(testRoot, "retention-sanitize.json");
    await File.WriteAllTextAsync(sanitizedRetentionPath,
        """{"Language":"fr","Theme":"sepia","AutoBackupRetention":99,"AutoRetentionEnabled":true,"AutoRetentionDays":-5,"AutoRetentionMaxItems":-2}""");
    var sanitizedRetention = new AppSettingsService(sanitizedRetentionPath);
    Assert(!sanitizedRetention.AutoRetentionEnabled && sanitizedRetention.AutoRetentionDays == 0 &&
           sanitizedRetention.AutoRetentionMaxItems == 0 && sanitizedRetention.Theme == "dark" &&
           sanitizedRetention.Language == "ko" && sanitizedRetention.AutoBackupRetention == 30,
        "잘못된 언어·테마·자동 백업/보존 설정 파일 값이 정규화되지 않았습니다.");

    var invalidDatabasePathSettingsPath = Path.Combine(testRoot, "invalid-db-path-settings.json");
    await File.WriteAllTextAsync(invalidDatabasePathSettingsPath, JsonSerializer.Serialize(new
    {
        DatabasePath = new string('x', 40000),
        Language = "en"
    }));
    var invalidDatabasePathSettings = new AppSettingsService(invalidDatabasePathSettingsPath);
    Assert(!invalidDatabasePathSettings.RecoveredFromCorruptSettings &&
           string.Equals(invalidDatabasePathSettings.DatabasePath,
               FindHistory.AppPaths.DefaultDatabasePath, StringComparison.OrdinalIgnoreCase) &&
           invalidDatabasePathSettings.Language == "en",
        "잘못된 DB 경로 설정이 기본 DB 경로로 보정되지 않거나 다른 설정을 잃었습니다.");
    LocalizationManager.Instance.SetLanguage(reloadedSettings.Language);
    Assert(LocalizationManager.Instance.Translate("최근 기록") == "Recent history" &&
           LocalizationManager.Instance.Translate("무결성 검사") == "Check integrity" &&
           LocalizationManager.Instance.Translate("검색 인덱스 재구축") == "Rebuild search index" &&
           LocalizationManager.Instance.Translate("화면 테마") == "Color theme",
        "영어 번역을 불러오지 못했습니다.");
    Assert(LocalizationManager.Instance.Translate("검색 실패: test") == "Search failed: test" &&
           LocalizationManager.Instance.Translate("'Test' 저장 검색을 덮어썼습니다.") ==
           "Overwrote saved search 'Test'.",
        "동적 상태 메시지를 영어로 번역하지 못했습니다.");
    LocalizationManager.Instance.SetLanguage("ko");
    Assert(LocalizationManager.Instance.Translate("최근 기록") == "최근 기록",
        "한국어로 되돌리지 못했습니다.");
    Assert(reloadedSettings.SavedSearches.Count == 1 &&
           reloadedSettings.SavedSearches[0] == savedSearch,
        "저장 검색이 설정 파일에서 원래 조건대로 복원되지 않았습니다.");
    reloadedSettings.RemoveSavedSearch(savedSearch.Id);
    Assert(new AppSettingsService(settingsPath).SavedSearches.Count == 0,
        "저장 검색 삭제가 설정 파일에 반영되지 않았습니다.");

    var overwriteSettingsPath = Path.Combine(testRoot, "saved-search-overwrite.json");
    var overwriteSettings = new AppSettingsService(overwriteSettingsPath);
    var originalSearch = savedSearch with { Id = Guid.NewGuid(), Name = "Overwrite Target" };
    var otherSearch = savedSearch with { Id = Guid.NewGuid(), Name = "Keep Other" };
    Assert(overwriteSettings.AddSavedSearch(originalSearch) &&
           overwriteSettings.AddSavedSearch(otherSearch),
        "저장 검색 덮어쓰기 테스트 준비에 실패했습니다.");
    var updatedSearch = originalSearch with
    {
        Name = "  overwrite target  ",
        SearchText = "updated",
        Extension = "pdf",
        Folder = Path.Combine(testRoot, "updated-folder"),
        CalendarDayCount = 30
    };
    var storedUpdate = overwriteSettings.UpdateSavedSearchByName(updatedSearch);
    Assert(storedUpdate is not null && storedUpdate.Id == originalSearch.Id &&
           storedUpdate.Name == "overwrite target" && storedUpdate.SearchText == "updated" &&
           storedUpdate.Extension == "pdf" &&
           storedUpdate.Folder == Path.Combine(testRoot, "updated-folder") &&
           storedUpdate.CalendarDayCount == 30 &&
           overwriteSettings.SavedSearches.Count == 2 &&
           overwriteSettings.SavedSearches.Single(search => search.Id == otherSearch.Id) == otherSearch &&
           new AppSettingsService(overwriteSettingsPath).SavedSearches
               .Single(search => search.Id == originalSearch.Id) == storedUpdate,
        "같은 이름의 저장 검색을 기존 ID와 다른 항목을 유지한 채 덮어쓰지 못했습니다.");
    Assert(overwriteSettings.UpdateSavedSearchByName(updatedSearch with { Name = "Missing" }) is null,
        "없는 저장 검색 이름을 덮어쓴 것으로 보고했습니다.");
    await AssertThrowsAsync(
        () => Task.Run(() => overwriteSettings.UpdateSavedSearchByName(updatedSearch with { Name = " " })),
        "빈 이름으로 저장 검색 덮어쓰기를 거부하지 않았습니다.");

    var normalizedSearchPath = Path.Combine(testRoot, "saved-search-normalize.json");
    var shortId = Guid.NewGuid();
    var duplicateId = Guid.NewGuid();
    var blankId = Guid.NewGuid();
    var longNameId = Guid.NewGuid();
    await File.WriteAllTextAsync(normalizedSearchPath, $$"""
        {"SavedSearches":[
          {"Id":"{{shortId}}","Name":"  Keep Me  ","SearchText":null,"Extension":null,"Folder":null,"ApplicationName":null},
          {"Id":"{{duplicateId}}","Name":"keep me","SearchText":"duplicate"},
          {"Id":"{{blankId}}","Name":"   ","SearchText":"blank"},
          {"Id":"00000000-0000-0000-0000-000000000000","Name":"Missing Id"},
          {"Id":"{{longNameId}}","Name":"{{new string('x', AppSettingsService.MaxSavedSearchNameLength + 1)}}"}
        ]}
        """);
    var normalizedSearchSettings = new AppSettingsService(normalizedSearchPath);
    Assert(normalizedSearchSettings.SavedSearches.Count == 1 &&
           normalizedSearchSettings.SavedSearches[0].Id == shortId &&
           normalizedSearchSettings.SavedSearches[0].Name == "Keep Me" &&
           normalizedSearchSettings.SavedSearches[0].SearchText == string.Empty &&
           normalizedSearchSettings.SavedSearches[0].Extension == string.Empty &&
           normalizedSearchSettings.SavedSearches[0].Folder == string.Empty &&
           normalizedSearchSettings.SavedSearches[0].ApplicationName == string.Empty &&
           !normalizedSearchSettings.RecoveredFromCorruptSettings,
        "Loaded saved searches were not normalized safely.");

    var normalizedSearchFolderPath = Path.Combine(testRoot, "saved-search-folder-normalize.json");
    var validSearchFolder = Path.Combine(testRoot, "SavedSearchFolder");
    await File.WriteAllTextAsync(normalizedSearchFolderPath, JsonSerializer.Serialize(new
    {
        SavedSearches = new[]
        {
            new SavedSearch(Guid.NewGuid(), "Valid Folder", "q", "", null,
                validSearchFolder + Path.DirectorySeparatorChar, null, null, false),
            new SavedSearch(Guid.NewGuid(), "Relative Folder", "q", "", null,
                "relative\\folder", null, null, false),
            new SavedSearch(Guid.NewGuid(), "Invalid Folder", "q", "", null,
                "bad\0folder", null, null, false)
        }
    }));
    var normalizedSearchFolders = new AppSettingsService(normalizedSearchFolderPath);
    Assert(!normalizedSearchFolders.RecoveredFromCorruptSettings &&
           normalizedSearchFolders.SavedSearches.Single(search => search.Name == "Valid Folder").Folder ==
           validSearchFolder &&
           normalizedSearchFolders.SavedSearches.Single(search => search.Name == "Relative Folder").Folder ==
           string.Empty &&
           normalizedSearchFolders.SavedSearches.Single(search => search.Name == "Invalid Folder").Folder ==
           string.Empty,
        "Saved search folder conditions were not normalized safely.");

    var normalizedSearchDatePath = Path.Combine(testRoot, "saved-search-date-normalize.json");
    var validSpecificDate = new DateTime(2026, 12, 15);
    await File.WriteAllTextAsync(normalizedSearchDatePath, JsonSerializer.Serialize(new
    {
        SavedSearches = new[]
        {
            new SavedSearch(Guid.NewGuid(), "Valid Specific", "q", "txt", null, "", 30,
                validSpecificDate, true),
            new SavedSearch(Guid.NewGuid(), "Max Specific", "q", "", null, "", null,
                DateTime.MaxValue, true),
            new SavedSearch(Guid.NewGuid(), "Min Specific", "q", "", null, "", null,
                DateTime.MinValue, true),
            new SavedSearch(Guid.NewGuid(), "Invalid Relative", "q", "", null, "", 14,
                validSpecificDate, false),
            new SavedSearch(Guid.NewGuid(), "No App Conflict", "q", "", null, "", null,
                null, false, ApplicationName: "Demo App", NoApplication: true)
        }
    }));
    var normalizedSearchDates = new AppSettingsService(normalizedSearchDatePath);
    var validSpecificLoaded = normalizedSearchDates.SavedSearches.Single(search =>
        search.Name == "Valid Specific");
    var maxSpecificLoaded = normalizedSearchDates.SavedSearches.Single(search =>
        search.Name == "Max Specific");
    var minSpecificLoaded = normalizedSearchDates.SavedSearches.Single(search =>
        search.Name == "Min Specific");
    var invalidRelativeLoaded = normalizedSearchDates.SavedSearches.Single(search =>
        search.Name == "Invalid Relative");
    var noAppConflictLoaded = normalizedSearchDates.SavedSearches.Single(search =>
        search.Name == "No App Conflict");
    Assert(!normalizedSearchDates.RecoveredFromCorruptSettings &&
           normalizedSearchDates.SavedSearches.Count == 5 &&
           validSpecificLoaded.SpecificDate == validSpecificDate &&
           validSpecificLoaded.CalendarDayCount is null &&
           maxSpecificLoaded.IsSpecificDate && maxSpecificLoaded.SpecificDate is null &&
           maxSpecificLoaded.CalendarDayCount is null &&
           minSpecificLoaded.IsSpecificDate && minSpecificLoaded.SpecificDate is null &&
           minSpecificLoaded.CalendarDayCount is null &&
           !invalidRelativeLoaded.IsSpecificDate &&
           invalidRelativeLoaded.SpecificDate is null &&
           invalidRelativeLoaded.CalendarDayCount is null &&
           noAppConflictLoaded.NoApplication &&
           noAppConflictLoaded.ApplicationName == string.Empty,
        "Saved search date and application conditions were not normalized safely.");

    var importedSearchDateTarget = new AppSettingsService(
        Path.Combine(testRoot, "saved-search-date-import.json"));
    importedSearchDateTarget.ImportSettings(normalizedSearchDatePath);
    Assert(importedSearchDateTarget.SavedSearches.Count == 5 &&
           importedSearchDateTarget.SavedSearches.Single(search =>
               search.Name == "Max Specific").SpecificDate is null &&
           importedSearchDateTarget.SavedSearches.Single(search =>
               search.Name == "Invalid Relative").CalendarDayCount is null,
        "Imported saved search date conditions were not normalized safely.");

    var cappedSavedSearchPath = Path.Combine(testRoot, "saved-search-normalize-limit.json");
    await File.WriteAllTextAsync(cappedSavedSearchPath, JsonSerializer.Serialize(new
    {
        SavedSearches = Enumerable.Range(0, AppSettingsService.MaxSavedSearches + 5)
            .Select(index => new SavedSearch(Guid.NewGuid(), $"S{index:D2}", "q", "",
                null, "", null, null, false))
    }));
    var cappedNormalized = new AppSettingsService(cappedSavedSearchPath);
    Assert(cappedNormalized.SavedSearches.Count == AppSettingsService.MaxSavedSearches &&
           cappedNormalized.SavedSearches[0].Name == "S00" &&
           cappedNormalized.SavedSearches[^1].Name == "S29",
        "Loaded saved searches exceeded the configured limit or lost order.");

    var normalizedExcludedPath = Path.Combine(testRoot, "excluded-folder-normalize.json");
    var validExcludedFolder = Path.Combine(testRoot, "ExcludedNormalized");
    await File.WriteAllTextAsync(normalizedExcludedPath, JsonSerializer.Serialize(new
    {
        ExcludedFolders = new[]
        {
            "", "relative", validExcludedFolder, validExcludedFolder.ToUpperInvariant(), "bad\0path"
        }
    }));
    var normalizedExcluded = new AppSettingsService(normalizedExcludedPath);
    Assert(!normalizedExcluded.RecoveredFromCorruptSettings &&
           normalizedExcluded.ExcludedFolders.SequenceEqual([validExcludedFolder]),
        "Loaded excluded folders were not normalized safely.");

    var cappedExcludedPath = Path.Combine(testRoot, "excluded-folder-normalize-limit.json");
    await File.WriteAllTextAsync(cappedExcludedPath, JsonSerializer.Serialize(new
    {
        ExcludedFolders = Enumerable.Range(0, 55)
            .Select(index => Path.Combine(testRoot, $"Excluded{index:D2}")).ToArray()
    }));
    var cappedExcluded = new AppSettingsService(cappedExcludedPath);
    Assert(cappedExcluded.ExcludedFolders.Count == 50 &&
           cappedExcluded.ExcludedFolders[0] == Path.Combine(testRoot, "Excluded00") &&
           cappedExcluded.ExcludedFolders[^1] == Path.Combine(testRoot, "Excluded49"),
        "Loaded excluded folders exceeded 50 entries or lost order.");

    var normalizedProjectPath = Path.Combine(testRoot, "project-normalize.json");
    var validProjectFolder = Path.Combine(testRoot, "ProjectValid");
    await File.WriteAllTextAsync(normalizedProjectPath, JsonSerializer.Serialize(new
    {
        Projects = new object?[]
        {
            new ProjectDefinition(Guid.Empty, "Bad Id", validProjectFolder),
            new ProjectDefinition(Guid.NewGuid(), "  ", validProjectFolder),
            new ProjectDefinition(Guid.NewGuid(), "Relative", "relative-folder"),
            new ProjectDefinition(Guid.NewGuid(), "  Valid Project  ", validProjectFolder),
            new ProjectDefinition(Guid.NewGuid(), "valid project", Path.Combine(testRoot, "DupName")),
            new ProjectDefinition(Guid.NewGuid(), "Duplicate Folder", validProjectFolder.ToUpperInvariant()),
            new ProjectDefinition(Guid.NewGuid(), new string('p', 65), Path.Combine(testRoot, "LongName"))
        }
    }));
    var normalizedProject = new AppSettingsService(normalizedProjectPath);
    Assert(!normalizedProject.RecoveredFromCorruptSettings &&
           normalizedProject.Projects.Count == 1 &&
           normalizedProject.Projects[0].Name == "Valid Project" &&
           normalizedProject.Projects[0].Folder == validProjectFolder,
        "Loaded projects were not normalized safely.");
    var cappedProjectPath = Path.Combine(testRoot, "project-normalize-limit.json");
    await File.WriteAllTextAsync(cappedProjectPath, JsonSerializer.Serialize(new
    {
        Projects = Enumerable.Range(0, 35)
            .Select(index => new ProjectDefinition(Guid.NewGuid(), $"Project {index:D2}",
                Path.Combine(testRoot, $"ProjectFolder{index:D2}"))).ToArray()
    }));
    var cappedProject = new AppSettingsService(cappedProjectPath);
    Assert(cappedProject.Projects.Count == 30 &&
           cappedProject.Projects[0].Name == "Project 00" &&
           cappedProject.Projects[^1].Name == "Project 29",
        "Loaded projects exceeded 30 entries or lost order.");

    var cappedSettings = new AppSettingsService(Path.Combine(testRoot, "saved-search-limit.json"));
    for (var index = 0; index < AppSettingsService.MaxSavedSearches; index++)
    {
        var search = savedSearch with { Id = Guid.NewGuid(), Name = $"Search {index:D2}" };
        Assert(cappedSettings.AddSavedSearch(search), "저장 검색이 30개 제한 전에 거부되었습니다.");
    }
    Assert(!cappedSettings.AddSavedSearch(savedSearch with { Id = Guid.NewGuid(), Name = "Search 30" }),
        "저장 검색 30개 제한을 초과해 항목을 추가했습니다.");
    cappedSettings.RemoveSavedSearch(cappedSettings.SavedSearches[0].Id);
    Assert(cappedSettings.AddSavedSearch(savedSearch with { Id = Guid.NewGuid(), Name = "Replacement" }),
        "저장 검색 삭제 뒤 빈 자리에 항목을 추가하지 못했습니다.");

    var dateRangeOptions = new DateRangeOption[]
    {
        new("전체 기간"), new("오늘", 1), new("최근 7일", 7), new("특정 날짜", IsSpecificDate: true)
    };
    var unsupportedSavedRange = savedSearch with { CalendarDayCount = 14 };
    Assert(SavedSearchDateRangeResolver.Resolve(unsupportedSavedRange, dateRangeOptions) == dateRangeOptions[0],
        "지원하지 않는 저장 검색 기간이 전체 기간으로 안전하게 대체되지 않았습니다.");
    var restoredSavedRange = SavedSearchDateRangeResolver.Resolve(savedSearch, dateRangeOptions);
    Assert(restoredSavedRange.CalendarDayCount == 7,
        "지원되는 저장 검색 기간을 다시 선택하지 못했습니다.");

    var blockedSettingsPath = Path.Combine(testRoot, "blocked-settings.json");
    var blockedSettings = new AppSettingsService(blockedSettingsPath);
    var originalConfiguredPath = blockedSettings.DatabasePath;
    Directory.CreateDirectory(blockedSettingsPath);
    await AssertThrowsAsync(
        () => Task.Run(() => blockedSettings.SetDatabasePath(movedPath)),
        "설정 저장 실패를 감지하지 못했습니다.");
    Assert(string.Equals(blockedSettings.DatabasePath, originalConfiguredPath, StringComparison.OrdinalIgnoreCase),
        "설정 저장 실패 후 메모리의 DB 경로가 디스크와 달라졌습니다.");
    await AssertThrowsAsync(
        () => Task.Run(() => blockedSettings.SetLanguage("en")),
        "언어 설정 저장 실패를 감지하지 못했습니다.");
    Assert(blockedSettings.Language == "ko", "언어 설정 저장 실패 뒤 메모리 값이 먼저 바뀌었습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SetTheme("light")),
        "테마 설정 저장 실패를 감지하지 못했습니다.");
    Assert(blockedSettings.Theme == "dark", "테마 설정 저장 실패 뒤 메모리 값이 먼저 바뀌었습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SetRecordingPaused(true)),
        "일시정지 설정 저장 실패를 감지하지 못했습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SetExcludedFolders([privateFolder])),
        "제외 폴더 설정 저장 실패를 감지하지 못했습니다.");
    Assert(!blockedSettings.RecordingPaused && blockedSettings.ExcludedFolders.Count == 0,
        "일시정지·제외 폴더 저장 실패 뒤 메모리 값이 변경되었습니다.");
    await AssertThrowsAsync(() => Task.Run(() => recordingSettings.SetExcludedFolders(["relative"])),
        "상대 경로 제외 폴더를 거부하지 않았습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SetFolderGrouping(true)),
        "폴더 그룹화 설정 저장 실패를 감지하지 못했습니다.");
    Assert(!blockedSettings.FolderGroupingEnabled,
        "폴더 그룹화 설정 저장 실패 뒤 메모리 값이 먼저 바뀌었습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SetAutoBackup(true, 3)),
        "자동 백업 설정 저장 실패를 감지하지 못했습니다.");
    Assert(!blockedSettings.AutoBackupEnabled && blockedSettings.AutoBackupRetention == 7,
        "자동 백업 설정 저장 실패 뒤 메모리 값이 먼저 바뀌었습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SetAutoRetention(true, 30, 0)),
        "자동 보존 설정 저장 실패를 감지하지 못했습니다.");
    Assert(!blockedSettings.AutoRetentionEnabled && blockedSettings.AutoRetentionDays == 0 &&
           blockedSettings.AutoRetentionMaxItems == 0,
        "자동 보존 설정 저장 실패 뒤 메모리 값이 먼저 바뀌었습니다.");
    Assert(!File.Exists(blockedSettingsPath + ".tmp"),
        "설정 저장 실패 뒤 임시 설정 파일이 남았습니다.");
    var failedExportTarget = Path.Combine(testRoot, "failed-export-target");
    Directory.CreateDirectory(failedExportTarget);
    await AssertThrowsAsync(() => Task.Run(() => settings.ExportSettings(failedExportTarget)),
        "폴더를 설정 내보내기 대상으로 지정했는데 실패하지 않았습니다.");
    Assert(Directory.Exists(failedExportTarget) && !File.Exists(failedExportTarget + ".tmp"),
        "설정 내보내기 실패 뒤 대상 폴더가 손상되었거나 임시 파일이 남았습니다.");

    var autoSettings = new AppSettingsService(Path.Combine(testRoot, "auto-settings.json"));
    var autoDirectory = Path.Combine(testRoot, "automatic-backups");
    var backupNow = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.FromHours(9));
    await using (var autoBackup = new AutoBackupService(database, autoSettings, logger,
                     autoDirectory, () => backupNow))
    {
        await autoBackup.CheckAsync();
        Assert(!Directory.Exists(autoDirectory), "꺼진 자동 백업이 폴더를 생성했습니다.");
        var disabledAutoStatus = autoBackup.GetStatus();
        Assert(!disabledAutoStatus.Enabled && disabledAutoStatus.BackupCount == 0 &&
               disabledAutoStatus.LastCheckSucceeded is null && disabledAutoStatus.LastBackupUtc is null,
            "꺼진 자동 백업의 상태가 초기값과 다릅니다.");
        autoSettings.SetAutoBackup(true, 3);
        await Task.WhenAll(autoBackup.CheckAsync(), autoBackup.CheckAsync());
        var automaticFiles = Directory.GetFiles(autoDirectory, "*.fhbackup");
        Assert(automaticFiles.Length == 1, "동시 검사에서 하루에 여러 백업을 만들었습니다.");
        var autoStatus = autoBackup.GetStatus();
        Assert(autoStatus.Enabled && autoStatus.Retention == 3 && autoStatus.BackupCount == 1 &&
               autoStatus.LastCheckSucceeded == true && autoStatus.LastFailureType is null &&
               autoStatus.LastBackupUtc == backupNow && autoStatus.LastCheckUtc == backupNow,
            "성공한 자동 백업 상태가 기록되지 않았습니다.");
        await using (var automaticDatabase = new RecentDatabase(automaticFiles[0]))
        {
            await automaticDatabase.InitializeAsync();
            Assert((await automaticDatabase.GetStatsAsync()).UniqueItems ==
                   (await database.GetStatsAsync()).UniqueItems, "자동 백업에 현재 기록이 없습니다.");
        }
        var manualPath = Path.Combine(autoDirectory, "manual.fhbackup");
        var autoSafetyCopyPath = Path.Combine(autoDirectory, "findhistory.db.bak");
        var malformedPath = Path.Combine(autoDirectory,
            Path.GetFileName(automaticFiles[0]).Replace("20261001T030000000Z", "invalid"));
        await File.WriteAllTextAsync(manualPath, "keep");
        await File.WriteAllTextAsync(autoSafetyCopyPath, "keep");
        await File.WriteAllTextAsync(malformedPath, "keep");
        for (var day = 0; day < 4; day++)
        {
            backupNow = backupNow.AddDays(1);
            await autoBackup.CheckAsync();
        }
        Assert(Directory.GetFiles(autoDirectory, "FindHistory-auto-*.fhbackup").Length == 4,
            "보관 개수 정리 또는 잘못된 파일명 보호가 실패했습니다.");
        Assert(!File.Exists(automaticFiles[0]), "가장 오래된 자동 백업이 정리되지 않았습니다.");
        Assert(File.Exists(manualPath) && File.Exists(autoSafetyCopyPath) && File.Exists(malformedPath),
            "자동 백업 정리가 수동 백업 또는 안전 사본을 삭제했습니다.");
        autoSettings.SetAutoBackup(true, 1);
        await autoBackup.CheckAsync();
        Assert(Directory.GetFiles(autoDirectory, "FindHistory-auto-*.fhbackup").Length == 2,
            "오늘 백업 후 보관 개수 변경이 적용되지 않았습니다.");
        Assert(autoBackup.GetStatus().BackupCount == 1,
            "보관 개수 정리 후 관리 자동 백업 수가 갱신되지 않았습니다.");
        autoSettings.SetAutoBackup(false, 1);
        backupNow = backupNow.AddDays(1);
        await autoBackup.CheckAsync();
        Assert(Directory.GetFiles(autoDirectory, "FindHistory-auto-*.fhbackup").Length == 2,
            "꺼진 자동 백업이 파일을 추가했습니다.");
        var rejectedAutomaticPath = Path.Combine(autoDirectory, "rejected.fhbackup");
        await AssertThrowsAsync(() => database.BackupToAsync(rejectedAutomaticPath,
                expectedDatabasePath: Path.Combine(testRoot, "different.db")),
            "DB 전환 후 잘못된 식별자로 자동 백업을 만들었습니다.");
        Assert(!File.Exists(rejectedAutomaticPath), "거부한 자동 백업 파일이 생성되었습니다.");
        await autoBackup.DisposeAsync();
        await AssertThrowsAsync(() => autoBackup.CheckAsync(), "종료된 자동 백업이 검사를 허용했습니다.");
    }

    var switchAutoSettings = new AppSettingsService(Path.Combine(testRoot, "switch-auto-settings.json"));
    switchAutoSettings.SetAutoBackup(true, 1);
    var firstAutoDbPath = Path.Combine(testRoot, "auto-first.db");
    var secondAutoDbPath = Path.Combine(testRoot, "auto-second.db");
    await using (var secondAutoDb = new RecentDatabase(secondAutoDbPath))
        await secondAutoDb.InitializeAsync();
    await using (var firstAutoDb = new RecentDatabase(firstAutoDbPath))
    {
        await firstAutoDb.InitializeAsync();
        var switchBackupDirectory = Path.Combine(testRoot, "switch-auto-backups");
        await using var switchAutoBackup = new AutoBackupService(firstAutoDb, switchAutoSettings, logger,
            switchBackupDirectory, () => backupNow);
        await switchAutoBackup.CheckAsync();
        await firstAutoDb.UseAsync(secondAutoDbPath);
        await switchAutoBackup.CheckAsync();
        Assert(Directory.GetFiles(switchBackupDirectory, "*.fhbackup").Length == 2,
            "같은 날 DB 전환 후 백업을 건너뛰거나 이전 DB 백업을 삭제했습니다.");
        switchAutoBackup.Start();
        await switchAutoBackup.DisposeAsync();
    }

    var failureAutoSettings = new AppSettingsService(Path.Combine(testRoot, "failure-auto-settings.json"));
    failureAutoSettings.SetAutoBackup(true, 3);
    var failureAutoDirectory = Path.Combine(testRoot, "failure-auto-backups");
    await using (var failureAutoDb = new RecentDatabase(Path.Combine(testRoot, "failure-auto.db")))
    {
        await failureAutoDb.InitializeAsync();
        await using var failureAutoBackup = new AutoBackupService(failureAutoDb, failureAutoSettings, logger,
            failureAutoDirectory, () => backupNow);
        await failureAutoBackup.CheckAsync();
        backupNow = backupNow.AddDays(1);
        await failureAutoBackup.CheckAsync();
        failureAutoSettings.SetAutoBackup(true, 1);
        backupNow = backupNow.AddDays(1);
        await failureAutoDb.DisposeAsync();
        await AssertThrowsAsync(() => failureAutoBackup.CheckAsync(),
            "닫힌 DB의 자동 백업 실패를 감지하지 못했습니다.");
        var failureAutoStatus = failureAutoBackup.GetStatus();
        Assert(failureAutoStatus.Enabled && failureAutoStatus.BackupCount == 2 &&
               failureAutoStatus.LastCheckSucceeded == false &&
               !string.IsNullOrWhiteSpace(failureAutoStatus.LastFailureType) &&
               failureAutoStatus.LastBackupUtc is not null,
            "자동 백업 실패 상태가 기록되지 않았거나 이전 성공 백업 정보를 잃었습니다.");
        Assert(Directory.GetFiles(failureAutoDirectory, "*.fhbackup").Length == 2,
            "자동 백업 실패 후 이전 백업을 정리했습니다.");
    }
    var blockedSearch = savedSearch with { Id = Guid.NewGuid() };
    await AssertThrowsAsync(
        () => Task.Run(() => blockedSettings.AddSavedSearch(blockedSearch)),
        "저장 검색 설정 저장 실패를 감지하지 못했습니다.");
    Assert(blockedSettings.SavedSearches.Count == 0,
        "저장 검색 설정 저장 실패 후 메모리 목록이 디스크와 달라졌습니다.");

    var settingsWithSearchPath = Path.Combine(testRoot, "settings-with-search.json");
    var settingsWithSearch = new AppSettingsService(settingsWithSearchPath);
    Assert(settingsWithSearch.AddSavedSearch(savedSearch), "설정 쓰기 실패 테스트의 준비에 실패했습니다.");
    File.Delete(settingsWithSearchPath);
    Directory.CreateDirectory(settingsWithSearchPath);
    await AssertThrowsAsync(
        () => Task.Run(() => settingsWithSearch.RemoveSavedSearch(savedSearch.Id)),
        "저장 검색 삭제의 설정 쓰기 실패를 감지하지 못했습니다.");
    Assert(settingsWithSearch.SavedSearches.Count == 1,
        "저장 검색 삭제 실패 후 메모리 목록만 먼저 바뀌었습니다.");

    var inaccessibleSettingsPath = Path.Combine(testRoot, "settings-is-a-directory.json");
    Directory.CreateDirectory(inaccessibleSettingsPath);
    await AssertThrowsAsync(
        () => Task.Run(() => new AppSettingsService(inaccessibleSettingsPath)),
        "읽을 수 없는 설정 경로를 기본 DB 경로로 조용히 대체했습니다.");

    var groupingBaseItem = new RecentItem(1, @"D:\GroupTest\Work\one.txt", "one.txt", "TXT", "파일",
        "one.lnk", firstDay, firstDay, 1, true);
    var groupingItems = new RecentItem[]
    {
        groupingBaseItem,
        groupingBaseItem with { Id = 2, TargetPath = @"d:\grouptest\WORK\two.txt" },
        groupingBaseItem with { Id = 3, TargetPath = @"D:\GroupTest\Work-old\three.txt" },
        groupingBaseItem with { Id = 4, TargetPath = "https://example.com/page" },
        groupingBaseItem with { Id = 5, TargetPath = "http://example.org/page" },
        groupingBaseItem with { Id = 6, TargetPath = "relative.txt" }
    };
    var groupedView = FolderGrouping.CreateView(groupingItems, true);
    var folderGroups = groupedView.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().ToArray();
    Assert(folderGroups.Length == 4 && folderGroups.Sum(group => group.ItemCount) == groupingItems.Length,
        "폴더 그룹화가 결과를 누락하거나 경로 대소문자를 별도 그룹으로 나눴습니다.");
    Assert(folderGroups.Single(group => string.Equals((string)group.Name, @"D:\GroupTest\Work",
        StringComparison.OrdinalIgnoreCase)).ItemCount == 2,
        "같은 상위 폴더의 항목을 한 그룹으로 묶지 못했습니다.");
    Assert(folderGroups.Single(group => (string)group.Name == "웹 주소").ItemCount == 2,
        "웹 주소를 별도 그룹으로 묶지 못했습니다.");
    var ungroupedView = FolderGrouping.CreateView(groupingItems, false);
    Assert(ungroupedView.Groups is null && ungroupedView.Cast<RecentItem>().Select(item => item.Id)
        .SequenceEqual(groupingItems.Select(item => item.Id)), "기본 목록 보기가 원래 순서를 유지하지 못했습니다.");
    Assert(FolderGrouping.GetFolderName(@"D:\") == @"D:\" &&
           FolderGrouping.GetFolderName(@"\\server\share\") == @"\\server\share\" &&
           FolderGrouping.GetFolderName(@"D:\GroupTest\Work\SubFolder\") == @"D:\GroupTest\Work" &&
           FolderGrouping.GetFolderName("invalid\0path") == "기타 경로",
        "루트·폴더 항목·잘못된 경로의 그룹명이 올바르지 않습니다.");
    Assert(FolderGrouping.CreateView(Array.Empty<RecentItem>(), true).IsEmpty,
        "빈 검색 결과 그룹화가 비어 있지 않습니다.");
    LocalizationManager.Instance.SetLanguage("en");
    Assert(FolderGrouping.GetFolderName("https://example.com") == "Web addresses" &&
           FolderGrouping.GetFolderName("relative.txt") == "Other paths",
        "폴더 그룹 이름이 영어로 번역되지 않았습니다.");
    LocalizationManager.Instance.SetLanguage("ko");

    var appGroupingItems = new[]
    {
        groupingBaseItem with { Id = 11, ApplicationName = "App A" },
        groupingBaseItem with { Id = 12, ApplicationName = "app a" },
        groupingBaseItem with { Id = 13, ApplicationName = "App B" },
        groupingBaseItem with { Id = 14, ApplicationName = null },
        groupingBaseItem with { Id = 15, ApplicationName = "   " }
    };
    var appGroupedView = ApplicationGrouping.CreateView(appGroupingItems, true);
    var appGroups = appGroupedView.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().ToArray();
    Assert(appGroups.Length == 3 &&
           appGroups.Single(group => string.Equals((string)group.Name, "App A",
               StringComparison.OrdinalIgnoreCase)).ItemCount == 2 &&
           appGroups.Single(group => (string)group.Name == "App B").ItemCount == 1 &&
           appGroups.Single(group => (string)group.Name == "앱 없음").ItemCount == 2,
        "앱 그룹화가 대소문자를 통합하거나 앱 없는 항목을 별도 그룹으로 묶지 못했습니다.");
    Assert(ApplicationGrouping.GetGroupName(null) == "앱 없음" &&
           ApplicationGrouping.CreateView([], true).IsEmpty,
        "앱 그룹 이름 또는 빈 결과 처리가 올바르지 않습니다.");
    LocalizationManager.Instance.SetLanguage("en");
    Assert(ApplicationGrouping.GetGroupName("") == "No application",
        "앱 없음 그룹 이름이 영어로 번역되지 않았습니다.");
    LocalizationManager.Instance.SetLanguage("ko");
    var projectsPath = Path.Combine(testRoot, "projects.json");
    var projectSettings = new AppSettingsService(projectsPath);
    var workProject = new ProjectDefinition(Guid.NewGuid(), " Work ", @"D:\GroupTest\Work\");
    var nestedProject = new ProjectDefinition(Guid.NewGuid(), "Nested", @"D:\GroupTest\Work\Nested");
    Assert(!projectSettings.ProjectGroupingEnabled && !projectSettings.ApplicationGroupingEnabled &&
           projectSettings.Projects.Count == 0,
        "새 설정에서 프로젝트 보기 또는 앱 보기가 활성화되어 있습니다.");
    projectSettings.SaveProject(workProject);
    projectSettings.SaveProject(nestedProject);
    projectSettings.SetFolderGrouping(true);
    projectSettings.SetProjectGrouping(true);
    var restoredProjects = new AppSettingsService(projectsPath);
    Assert(restoredProjects.ProjectGroupingEnabled && !restoredProjects.FolderGroupingEnabled &&
           !restoredProjects.ApplicationGroupingEnabled &&
           restoredProjects.Projects.Count == 2 && restoredProjects.Projects[0].Name == "Work" &&
           restoredProjects.Projects[0].Folder == @"D:\GroupTest\Work",
        "프로젝트 설정의 정규화·재시작 복원·보기 배타 적용이 실패했습니다.");
    var projectItems = groupingItems.Append(groupingBaseItem with
    {
        Id = 7, TargetPath = @"D:\GroupTest\Work\Nested\nested.txt", DisplayName = "nested.txt"
    }).ToArray();
    var projectView = ProjectGrouping.CreateView(projectItems, restoredProjects.Projects);
    var projectGroups = projectView.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().ToArray();
    Assert(projectGroups.Length == 3 && projectGroups.Sum(group => group.ItemCount) == projectItems.Length &&
           projectGroups.Single(group => (string)group.Name == "프로젝트: Work").ItemCount == 2 &&
           projectGroups.Single(group => (string)group.Name == "프로젝트: Nested").ItemCount == 1 &&
           projectGroups.Single(group => (string)group.Name == "프로젝트 없음").ItemCount == 4,
        "프로젝트 그룹화의 대소문자·하위 폴더·형제 경계·미지정 항목이 올바르지 않습니다.");
    Assert(ProjectGrouping.GetGroupName(nestedProject.Folder, restoredProjects.Projects) == "프로젝트: Nested" &&
           ProjectGrouping.GetGroupName("invalid\0path", restoredProjects.Projects) == "프로젝트 없음" &&
           ProjectGrouping.CreateView([], restoredProjects.Projects).IsEmpty,
        "프로젝트 기준 폴더 자체·잘못된 경로·빈 결과 처리가 실패했습니다.");
    Assert(projectGroups.Single(group => (string)group.Name == "프로젝트: Work").Items
               .Cast<RecentItem>().Select(item => item.Id).SequenceEqual([1L, 2L]) &&
           projectView.Cast<RecentItem>().All(item => projectItems.Any(original => ReferenceEquals(item, original))),
        "프로젝트 그룹화가 결과 순서 또는 원본 항목을 변경했습니다.");
    LocalizationManager.Instance.SetLanguage("en");
    Assert(ProjectGrouping.GetGroupName("https://example.com", restoredProjects.Projects) == "No project" &&
           ProjectGrouping.GetGroupName(groupingBaseItem.TargetPath, restoredProjects.Projects) == "Project: Work",
        "프로젝트 그룹 이름의 영어 번역이 실패했습니다.");
    LocalizationManager.Instance.SetLanguage("ko");
    foreach (var invalid in new[]
    {
        workProject with { Id = Guid.NewGuid(), Name = "work", Folder = @"D:\Other" },
        workProject with { Id = Guid.NewGuid(), Name = "Other" },
        workProject with { Name = " " }, workProject with { Name = new string('x', 65) },
        workProject with { Folder = "relative" }, workProject with { Id = Guid.Empty }
    })
        await AssertThrowsAsync(() => Task.Run(() => projectSettings.SaveProject(invalid)),
            "중복·빈 이름·길이·상대 경로·빈 ID 프로젝트를 거부하지 않았습니다.");
    Assert(projectSettings.Projects.Count == 2, "검증 실패가 프로젝트 설정을 변경했습니다.");
    projectSettings.SaveProject(workProject with { Name = "Renamed" });
    Assert(new AppSettingsService(projectsPath).Projects.Single(project => project.Id == workProject.Id).Name == "Renamed",
        "프로젝트 수정이 저장되지 않았습니다.");
    projectSettings.RemoveProject(nestedProject.Id);
    Assert(new AppSettingsService(projectsPath).Projects.Count == 1 &&
           ProjectGrouping.GetGroupName(@"D:\GroupTest\Work\Nested\nested.txt", projectSettings.Projects) == "프로젝트: Renamed",
        "프로젝트 삭제 후 상위 프로젝트가 적용되지 않았습니다.");
    projectSettings.SetApplicationGrouping(true);
    Assert(projectSettings.ApplicationGroupingEnabled && !projectSettings.FolderGroupingEnabled &&
           !projectSettings.ProjectGroupingEnabled,
        "앱 보기 활성화가 폴더·프로젝트 보기를 해제하지 않았습니다.");
    var restoredApplicationGrouping = new AppSettingsService(projectsPath);
    Assert(restoredApplicationGrouping.ApplicationGroupingEnabled &&
           !restoredApplicationGrouping.FolderGroupingEnabled &&
           !restoredApplicationGrouping.ProjectGroupingEnabled,
        "앱 보기 설정이 재시작 후 복원되지 않았습니다.");
    projectSettings.SetFolderGrouping(true);
    Assert(projectSettings.FolderGroupingEnabled && !projectSettings.ProjectGroupingEnabled &&
           !projectSettings.ApplicationGroupingEnabled,
        "폴더 보기 활성화가 프로젝트·앱 보기를 해제하지 않았습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SaveProject(workProject)),
        "프로젝트 저장 실패를 감지하지 못했습니다.");
    await AssertThrowsAsync(() => Task.Run(() => blockedSettings.SetProjectGrouping(true)),
        "프로젝트 보기 저장 실패를 감지하지 못했습니다.");
    Assert(blockedSettings.Projects.Count == 0 && !blockedSettings.ProjectGroupingEnabled,
        "프로젝트 저장 실패 후 메모리 설정이 변경되었습니다.");
    var limitedProjects = new AppSettingsService(Path.Combine(testRoot, "project-limit.json"));
    for (var index = 0; index < 30; index++)
        limitedProjects.SaveProject(new ProjectDefinition(Guid.NewGuid(), "Project " + index, @"D:\Limit\" + index));
    await AssertThrowsAsync(() => Task.Run(() => limitedProjects.SaveProject(workProject)),
        "프로젝트 30개 상한이 적용되지 않았습니다.");
    Assert(limitedProjects.Projects.Count == 30, "프로젝트 상한 실패 후 목록이 변경되었습니다.");
    var failedProjectsPath = Path.Combine(testRoot, "failed-projects.json");
    var failedProjects = new AppSettingsService(failedProjectsPath);
    failedProjects.SaveProject(workProject);
    failedProjects.SetProjectGrouping(true);
    Directory.CreateDirectory(failedProjectsPath + ".tmp");
    await AssertThrowsAsync(() => Task.Run(() => failedProjects.RemoveProject(workProject.Id)),
        "프로젝트 삭제 저장 실패를 감지하지 못했습니다.");
    await AssertThrowsAsync(() => Task.Run(() => failedProjects.SetFolderGrouping(true)),
        "보기 전환 저장 실패를 감지하지 못했습니다.");
    Assert(failedProjects.Projects.Count == 1 && failedProjects.ProjectGroupingEnabled &&
           !failedProjects.FolderGroupingEnabled && new AppSettingsService(failedProjectsPath).Projects.Count == 1,
        "저장 실패가 프로젝트 목록 또는 보기 설정을 변경했습니다.");

    var fixtureIndex = Array.IndexOf(args, "--project-ui-db");
    if (fixtureIndex >= 0 && fixtureIndex + 1 < args.Length)
    {
        await using var fixtureDatabase = new RecentDatabase(args[fixtureIndex + 1]);
        await fixtureDatabase.InitializeAsync();
        await fixtureDatabase.UpsertManyAsync(projectItems.Select(item => new RecentItemCandidate(
            item.TargetPath, item.DisplayName, item.Extension, item.ItemKind, item.SourceLinkPath, item.LastSeen, item.Exists)).ToArray());
    }

    var existenceDatabasePath = Path.Combine(testRoot, "existence.db");
    await using (var existenceDatabase = new RecentDatabase(existenceDatabasePath))
    {
        await existenceDatabase.InitializeAsync();
        var existenceFile = Path.Combine(testRoot, "existence-file.txt");
        var existenceFolder = Path.Combine(testRoot, "existence-folder");
        Directory.CreateDirectory(existenceFolder);
        var existenceCandidate = new RecentItemCandidate(existenceFile, "existence-file.txt", "TXT", "파일",
            "existence-source.lnk", firstDay, true);
        await existenceDatabase.UpsertManyAsync([
            existenceCandidate,
            new RecentItemCandidate(existenceFolder, "existence-folder", "", "폴더", "folder.lnk", firstDay, false),
            new RecentItemCandidate("https://example.com/existence", "existence-web", "", "웹", "web.url", firstDay, true),
            new RecentItemCandidate("\\\\unreachable-server\\share\\file.txt", "existence-network", "TXT", "파일", "network.lnk", firstDay, true)
        ]);
        var beforeExistence = await existenceDatabase.GetDiagnosticsAsync();
        var firstExistenceBatch = await existenceDatabase.RefreshExistenceBatchAsync(limit: 2);
        Assert(firstExistenceBatch.CheckedItems == 2 && firstExistenceBatch.ChangedItems == 2 && firstExistenceBatch.NextId > 0,
            "파일 삭제·폴더 존재 확인 또는 배치 제한이 적용되지 않았습니다.");
        var skippedExistenceBatch = await existenceDatabase.RefreshExistenceBatchAsync(firstExistenceBatch.NextId, 2);
        Assert(skippedExistenceBatch.ChangedItems == 0,
            "웹 주소 또는 네트워크 경로의 상태를 자동 검사로 변경했습니다.");
        var completedExistenceBatch = await existenceDatabase.RefreshExistenceBatchAsync(skippedExistenceBatch.NextId, 2);
        Assert(completedExistenceBatch.NextId == 0 && completedExistenceBatch.CheckedItems == 0,
            "존재 상태 배치 순환이 목록 끝에서 재시작하지 않았습니다.");
        Assert((await existenceDatabase.GetDiagnosticsAsync()) == beforeExistence,
            "존재 상태 갱신이 기록 수·열기 횟수·날짜 이벤트를 변경했습니다.");
        Assert((await existenceDatabase.SearchWithStatsAsync("existence-file", null,
            filters: new HistoryFilters(Exists: false))).Items.Count == 1,
            "파일 존재 상태 변경이 검색 필터에 반영되지 않았습니다.");
        await File.WriteAllTextAsync(existenceFile, "restored");
        var restoredExistence = await existenceDatabase.RefreshExistenceBatchAsync();
        Assert(restoredExistence.ChangedItems == 1 && (await existenceDatabase.SearchAsync("existence-file", null)).Single().Exists,
            "복원된 파일의 존재 상태를 갱신하지 못했습니다.");
        Assert(FileExistenceProbe.Check("https://example.com") is null &&
               FileExistenceProbe.Check("relative-path.txt") is null &&
               FileExistenceProbe.Check("\\\\unreachable-server\\share\\file.txt") is null,
            "네트워크·웹·상대 경로를 건너뛰지 않았습니다.");
        var unknownExistence = await existenceDatabase.RefreshExistenceBatchAsync(existenceProbe: _ => null);
        Assert(unknownExistence.ChangedItems == 0,
            "확인할 수 없는 경로를 없는 파일로 처리했습니다.");
        // A fresh shortcut capture must win over an older filesystem snapshot.
        var newerCaptureApplied = false;
        await existenceDatabase.RefreshExistenceBatchAsync(existenceProbe: path =>
        {
            if (path != existenceFile) return null;
            existenceDatabase.UpsertAsync(existenceCandidate with { LinkWriteTime = firstDay.AddSeconds(1) })
                .GetAwaiter().GetResult();
            newerCaptureApplied = true;
            return false;
        });
        Assert(newerCaptureApplied && (await existenceDatabase.SearchAsync("existence-file", null)).Single().Exists,
            "오래된 존재 상태 검사가 최신 수집 결과를 덮어썼습니다.");
        using (var cancelledExistence = new CancellationTokenSource())
        {
            cancelledExistence.Cancel();
            await AssertThrowsAsync(() => existenceDatabase.RefreshExistenceBatchAsync(cancellationToken: cancelledExistence.Token),
                "취소된 존재 상태 검사 작업이 실행되었습니다.");
        }
        await AssertThrowsAsync(() => existenceDatabase.RefreshExistenceBatchAsync(limit: 0),
            "잘못된 존재 상태 배치 크기를 거부하지 않았습니다.");

        var switchedExistencePath = Path.Combine(testRoot, "existence-switched.db");
        await using (var switchedExistenceDatabase = new RecentDatabase(switchedExistencePath))
        {
            await switchedExistenceDatabase.InitializeAsync();
            await switchedExistenceDatabase.UpsertAsync(existenceCandidate);
        }
        var switchedDuringProbe = false;
        var switchedResult = await existenceDatabase.RefreshExistenceBatchAsync(existenceProbe: _ =>
        {
            if (!switchedDuringProbe)
            {
                existenceDatabase.UseAsync(switchedExistencePath).GetAwaiter().GetResult();
                switchedDuringProbe = true;
            }
            return false;
        });
        Assert(switchedResult.ChangedItems == 0 && switchedResult.NextId == 0 &&
               (await existenceDatabase.SearchAsync("existence-file", null)).Single().Exists,
            "DB 전환 후 이전 DB의 검사 결과를 적용했습니다.");
        File.Delete(existenceFile);
        var existenceChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var existenceMonitor = new FileExistenceMonitor(existenceDatabase, logger))
        {
            existenceMonitor.HistoryChanged += (_, _) => existenceChanged.TrySetResult();
            existenceMonitor.Start();
            await existenceChanged.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await existenceMonitor.DisposeAsync();
            await existenceMonitor.DisposeAsync();
            Assert(!(await existenceDatabase.SearchAsync("existence-file", null)).Single().Exists,
                "백그라운드 존재 상태 갱신 또는 변경 알림이 동작하지 않았습니다.");
        }
    }

    var storageDatabasePath = Path.Combine(testRoot, "storage", "findhistory.db");
    await using (var storageDatabase = new RecentDatabase(storageDatabasePath))
    {
        await storageDatabase.InitializeAsync();
        var preservedFilePath = Path.Combine(testRoot, "preserved-storage-file.txt");
        await File.WriteAllTextAsync(preservedFilePath, "original file stays intact");
        await storageDatabase.UpsertAsync(new RecentItemCandidate(preservedFilePath,
            "preserved-storage-file.txt", "TXT", "파일", "storage-source.lnk",
            DateTimeOffset.UtcNow, true));
        var storageDiagnosticsBefore = await storageDatabase.GetDiagnosticsAsync();
        await using (var storageFixture = new Microsoft.Data.Sqlite.SqliteConnection(
                         $"Data Source={storageDatabasePath};Pooling=False"))
        {
            await storageFixture.OpenAsync();
            await using var storageCommand = storageFixture.CreateCommand();
            // Generate free pages without deleting any application history.
            storageCommand.CommandText = """
                CREATE TABLE storage_test_waste (payload BLOB);
                WITH RECURSIVE numbers(n) AS (
                    SELECT 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 200
                ) INSERT INTO storage_test_waste SELECT zeroblob(8192) FROM numbers;
                DROP TABLE storage_test_waste;
                """;
            await storageCommand.ExecuteNonQueryAsync();
        }
        var storageBefore = await storageDatabase.GetStorageStatisticsAsync();
        Assert(storageBefore.DatabasePath == storageDatabasePath && storageBefore.FreeBytes > 0 &&
               storageBefore.AllocatedBytes >= storageBefore.FreeBytes && storageBefore.DatabaseBytes > 0 &&
               storageBefore.TotalFileBytes == storageBefore.DatabaseBytes + storageBefore.WalBytes + storageBefore.SharedMemoryBytes,
            "저장 공간 통계가 DB 파일과 빈 페이지를 올바르게 계산하지 못했습니다.");
        await AssertThrowsAsync(() => storageDatabase.CompactAsync(Path.Combine(testRoot, "wrong-storage.db")),
            "다른 DB 경로의 공간 정리를 거부하지 않았습니다.");
        using (var cancelledCompaction = new CancellationTokenSource())
        {
            cancelledCompaction.Cancel();
            await AssertThrowsAsync(() => storageDatabase.CompactAsync(storageDatabasePath, cancelledCompaction.Token),
                "취소된 공간 정리 작업이 실행되었습니다.");
        }
        Assert((await storageDatabase.GetStorageStatisticsAsync()).FreeBytes == storageBefore.FreeBytes,
            "거부되거나 취소된 공간 정리 작업이 DB를 변경했습니다.");
        var storageAfter = await storageDatabase.CompactAsync(storageDatabasePath);
        Assert(storageAfter.FreeBytes == 0 && storageAfter.AllocatedBytes < storageBefore.AllocatedBytes &&
               storageAfter.DatabaseBytes < storageBefore.DatabaseBytes,
            "공간 정리가 빈 페이지 또는 실제 DB 파일 크기를 줄이지 못했습니다.");
        Assert((await storageDatabase.GetDiagnosticsAsync()) == storageDiagnosticsBefore,
            "공간 정리가 기록 또는 통계를 변경했습니다.");
        Assert((await storageDatabase.SearchAsync("preserved", null)).Count == 1 &&
               (await storageDatabase.GetDailyActivityAsync(new HistoryDateRange(
                   DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), "storage test"))).Count == 1,
            "공간 정리 후 검색 또는 날짜 기록이 유지되지 않았습니다.");
        Assert(await File.ReadAllTextAsync(preservedFilePath) == "original file stays intact",
            "공간 정리가 원본 파일을 변경했습니다.");
        await using (var storageIntegrity = new Microsoft.Data.Sqlite.SqliteConnection(
                         $"Data Source={storageDatabasePath};Pooling=False"))
        {
            await storageIntegrity.OpenAsync();
            await using var integrityCommand = storageIntegrity.CreateCommand();
            integrityCommand.CommandText = "PRAGMA integrity_check;";
            Assert(string.Equals(Convert.ToString(await integrityCommand.ExecuteScalarAsync()), "ok"),
                "공간 정리 후 DB 무결성 검사가 실패했습니다.");
        }
        await Task.WhenAll(storageDatabase.CompactAsync(storageDatabasePath),
            storageDatabase.ExportToAsync(Path.Combine(testRoot, "compact-export.json"), "json"),
            storageDatabase.SearchAsync("preserved", null));
        Assert((await storageDatabase.GetDiagnosticsAsync()) == storageDiagnosticsBefore,
            "동시 공간 정리·내보내기·검색이 기록을 변경했습니다.");
        await storageDatabase.DisposeAsync();
        await AssertThrowsAsync(() => storageDatabase.GetStorageStatisticsAsync(),
            "종료된 DB의 저장 공간 조회를 거부하지 않았습니다.");
        await AssertThrowsAsync(() => storageDatabase.CompactAsync(storageDatabasePath),
            "종료된 DB의 공간 정리를 거부하지 않았습니다.");
    }

    {
        var deletionRoot = Path.Combine(testRoot, "history-deletion");
        var deletionDbPath = Path.Combine(deletionRoot, "findhistory.db");
        var deletionFolder = Path.Combine(deletionRoot, "files");
        Directory.CreateDirectory(deletionFolder);
        var deletionOpenTime = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        var deleteTarget = Path.Combine(deletionFolder, "delete-me.txt");
        var keepTarget = Path.Combine(deletionFolder, "keep-me.pdf");
        var deleteRecentCandidate = new RecentItemCandidate(
            deleteTarget, "delete-me.txt", "TXT", "파일",
            Path.Combine(deletionRoot, "delete-recent.lnk"), deletionOpenTime, true,
            CollectionSource.Recent, RecordConfidence.Exact);
        var deleteJumpCandidate = new RecentItemCandidate(
            deleteTarget, "delete-me.txt", "TXT", "파일",
            Path.Combine(deletionRoot, "delete-jump.lnk"), deletionOpenTime.AddMinutes(30), true,
            CollectionSource.JumpList, RecordConfidence.Estimated);
        var keepCandidate = new RecentItemCandidate(
            keepTarget, "keep-me.pdf", "PDF", "파일",
            Path.Combine(deletionRoot, "keep-recent.lnk"), deletionOpenTime, true,
            CollectionSource.Recent, RecordConfidence.Exact);
        await using (var deletionDatabase = new RecentDatabase(deletionDbPath))
        {
            await deletionDatabase.InitializeAsync();
            await deletionDatabase.UpsertAsync(deleteRecentCandidate);
            await deletionDatabase.UpsertAsync(deleteJumpCandidate);
            await deletionDatabase.UpsertAsync(keepCandidate);
            var deleteItem = (await deletionDatabase.SearchAsync("delete-me", null)).Single();
            var keepItem = (await deletionDatabase.SearchAsync("keep-me", null)).Single();

            await AssertThrowsAsync(() => deletionDatabase.DeleteHistoryItemsAsync(string.Empty, null),
                "검색 조건 없는 전체 기록 삭제가 거부되지 않았습니다.");
            await AssertThrowsAsync(
                () => deletionDatabase.DeleteHistoryItemsAsync(string.Empty, null, new HistoryFilters()),
                "빈 필터의 전체 기록 삭제가 거부되지 않았습니다.");
            await AssertThrowsAsync(() => deletionDatabase.CountHistoryDeletionCandidatesAsync("", null),
                "조건 없는 삭제 대상 수 조회가 거부되지 않았습니다.");
            await AssertThrowsAsync(() => deletionDatabase.DeleteHistoryItemsByIdsAsync([]),
                "빈 항목 선택 삭제가 거부되지 않았습니다.");

            var beforeEvents = await ReadScalarLongAsync(deletionDbPath,
                $"SELECT COUNT(*) FROM open_events WHERE recent_item_id = {deleteItem.Id};");
            var beforeSources = await ReadScalarLongAsync(deletionDbPath,
                $"SELECT COUNT(*) FROM recent_item_sources WHERE recent_item_id = {deleteItem.Id};");
            Assert(beforeEvents == 2 && beforeSources == 2,
                "기록 삭제 테스트 준비: 삭제 대상의 이벤트·수집원 행이 예상과 다릅니다.");
            Assert(await deletionDatabase.CountHistoryDeletionCandidatesAsync("delete-me", null) == 1 &&
                   await deletionDatabase.CountHistoryDeletionCandidatesAsync(string.Empty, null,
                       new HistoryFilters(Extension: "txt")) == 1,
                "삭제 대상 수가 검색 결과와 일치하지 않습니다.");

            var deletion = await deletionDatabase.DeleteHistoryItemsByIdsAsync([deleteItem.Id]);
            Assert(deletion.DeletedItems == 1 && deletion.DeletedEvents == beforeEvents &&
                   deletion.DeletedSources == beforeSources,
                "선택 항목 삭제 결과의 항목·이벤트·수집원 수가 실제 삭제 행과 다릅니다.");
            Assert(await ReadScalarLongAsync(deletionDbPath,
                       $"SELECT COUNT(*) FROM recent_items WHERE id = {deleteItem.Id};") == 0 &&
                   await ReadScalarLongAsync(deletionDbPath,
                       "SELECT COUNT(*) FROM open_events WHERE recent_item_id NOT IN (SELECT id FROM recent_items);") == 0 &&
                   await ReadScalarLongAsync(deletionDbPath,
                       "SELECT COUNT(*) FROM recent_item_sources WHERE recent_item_id NOT IN (SELECT id FROM recent_items);") == 0,
                "삭제한 항목의 자식 이벤트·수집원 행이 남아 있습니다.");
            var remainingItems = await deletionDatabase.SearchWithStatsAsync(string.Empty, null);
            Assert(remainingItems.Items.Count == 1 && remainingItems.Items[0].Id == keepItem.Id &&
                   (await deletionDatabase.SearchAsync("delete-me", null)).Count == 0,
                "선택 삭제가 다른 항목을 지우거나 삭제한 항목을 남겼습니다.");
            var afterDeletionStats = await deletionDatabase.GetStatsAsync();
            var afterDeletionDiagnostics = await deletionDatabase.GetDiagnosticsAsync();
            var afterDeletionSourceDiagnostics = await deletionDatabase.GetSourceDiagnosticsAsync();
            Assert(afterDeletionStats is { UniqueItems: 1, TotalOpenCount: 1 } &&
                   afterDeletionDiagnostics is
                       { UniqueItems: 1, TotalOpenCount: 1, StoredEvents: 1, EstimatedEvents: 0 } &&
                   afterDeletionSourceDiagnostics.Sum(item => item.EventCount) ==
                       afterDeletionDiagnostics.StoredEvents &&
                   afterDeletionSourceDiagnostics.Sum(item => item.OpenCount) ==
                       afterDeletionDiagnostics.TotalOpenCount,
                "기록 삭제 후 통계·수집원 진단 값이 남은 기록과 일치하지 않습니다.");
            await AssertFtsIntegrityAsync(deletionDbPath);

            var tombstones = await deletionDatabase.GetDeletionTombstonesAsync();
            Assert(tombstones.Count == 1 &&
                   string.Equals(tombstones[0].TargetPath, deleteTarget, StringComparison.OrdinalIgnoreCase) &&
                   tombstones[0].DeletedUtc == deletion.DeletedUtc,
                "삭제한 항목의 경로와 시각이 재수집 차단 정보에 기록되지 않았습니다.");

            await deletionDatabase.UpsertAsync(deleteRecentCandidate);
            await deletionDatabase.UpsertAsync(deleteRecentCandidate with { LinkWriteTime = deletion.DeletedUtc });
            Assert((await deletionDatabase.SearchAsync("delete-me", null)).Count == 0,
                "삭제 시각과 같거나 이전인 원본 후보가 다시 기록되었습니다.");
            await deletionDatabase.UpsertAsync(deleteRecentCandidate with
            {
                LinkWriteTime = deletion.DeletedUtc.AddTicks(1)
            });
            var reAddedItem = (await deletionDatabase.SearchAsync("delete-me", null)).Single();
            Assert(reAddedItem.OpenCount == 1 &&
                   reAddedItem.Source == CollectionSource.Recent,
                "삭제 시각보다 새로운 열기 기록이 다시 추가되지 않았습니다.");
            var secondDeletion = await deletionDatabase.DeleteHistoryItemsByIdsAsync([reAddedItem.Id]);
            var updatedTombstones = await deletionDatabase.GetDeletionTombstonesAsync();
            Assert(secondDeletion.DeletedItems == 1 &&
                   updatedTombstones.Count == 1 &&
                   updatedTombstones[0].DeletedUtc >= deletion.DeletedUtc,
                "다시 추가된 항목을 삭제했을 때 재수집 차단 정보가 갱신되지 않았습니다.");
        }

        var filterDbPath = Path.Combine(deletionRoot, "filter", "findhistory.db");
        var folderA = Path.Combine(deletionRoot, "folder-a");
        var folderB = Path.Combine(deletionRoot, "folder-b");
        var day1 = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var day2 = day1.AddDays(1);
        var day3 = day1.AddDays(2);
        var day4 = day1.AddDays(3);
        var aTarget = Path.Combine(folderA, "a-file.txt");
        var bTarget = Path.Combine(folderA, "b-doc.pdf");
        var cTarget = Path.Combine(folderB, "c-note.txt");
        var dTarget = Path.Combine(folderB, "d-data.csv");
        RecentItemCandidate FilterCandidate(string target, string extension, DateTimeOffset time,
            CollectionSource source, RecordConfidence confidence, bool exists,
            string? appName = null) =>
            new(target, Path.GetFileName(target), extension, "파일",
                Path.Combine(deletionRoot, Path.GetFileName(target) + ".lnk"), time, exists,
                source, confidence, appName is null ? null : "0123456789abcdef",
                appName, appName is null ? null : "catalog");
        await using (var filterDatabase = new RecentDatabase(filterDbPath))
        {
            await filterDatabase.InitializeAsync();
            await filterDatabase.UpsertAsync(FilterCandidate(aTarget, "TXT", day1,
                CollectionSource.Recent, RecordConfidence.Exact, true, "App One"));
            await filterDatabase.UpsertAsync(FilterCandidate(aTarget, "TXT", day3,
                CollectionSource.Recent, RecordConfidence.Exact, true, "App One"));
            await filterDatabase.UpsertAsync(FilterCandidate(bTarget, "PDF", day2,
                CollectionSource.JumpList, RecordConfidence.Estimated, true, "App Two"));
            await filterDatabase.UpsertAsync(FilterCandidate(bTarget, "PDF", day4,
                CollectionSource.JumpList, RecordConfidence.Estimated, true, "App Two"));
            await filterDatabase.UpsertAsync(FilterCandidate(cTarget, "TXT", day1,
                CollectionSource.RecentDocs, RecordConfidence.Estimated, true));
            await filterDatabase.UpsertAsync(FilterCandidate(dTarget, "CSV", day4,
                CollectionSource.Recent, RecordConfidence.Exact, false, "App Three"));

            await AssertThrowsAsync(() => filterDatabase.CountHistoryDeletionCandidatesAsync("", null, new HistoryFilters()),
                "빈 필터로 삭제 대상 수를 조회했습니다.");
            await AssertThrowsAsync(() => filterDatabase.DeleteHistoryItemsAsync(
                    "", new HistoryDateRange(day4, day2, "잘못된 범위")),
                "종료 시각이 시작 시각보다 빠른 삭제 날짜 범위가 거부되지 않았습니다.");
            Assert(await filterDatabase.CountHistoryDeletionCandidatesAsync("", null,
                       new HistoryFilters(ApplicationName: "App One")) == 1 &&
                   await filterDatabase.CountHistoryDeletionCandidatesAsync("", null,
                       new HistoryFilters(CollectionSource: CollectionSource.JumpList)) == 1 &&
                   await filterDatabase.CountHistoryDeletionCandidatesAsync("", null,
                       new HistoryFilters(NoApplication: true)) == 1 &&
                   await filterDatabase.CountHistoryDeletionCandidatesAsync("", null,
                       new HistoryFilters(Exists: false)) == 1 &&
                   await filterDatabase.CountHistoryDeletionCandidatesAsync("", null,
                       new HistoryFilters(Extension: "txt")) == 2 &&
                   await filterDatabase.CountHistoryDeletionCandidatesAsync("b-doc", null,
                       new HistoryFilters("pdf", true, folderA, CollectionSource.JumpList, "App Two"),
                       new CancellationToken()) == 1,
                "앱·출처·검색어·확장자·폴더·존재 상태 삭제 대상 수가 일치하지 않습니다.");
            var day2Range = new HistoryDateRange(day2.AddHours(-1), day2.AddHours(1), "둘째 날");
            Assert(await filterDatabase.CountHistoryDeletionCandidatesAsync("", day2Range) == 1 &&
                   await filterDatabase.CountHistoryDeletionCandidatesAsync("b-doc", day2Range) == 1 &&
                   await filterDatabase.CountHistoryDeletionCandidatesAsync("d-data", day2Range) == 0,
                "날짜 조건 삭제 대상 수가 이벤트 범위와 일치하지 않습니다.");

            var txtExpectedEvents = await ReadScalarLongAsync(filterDbPath,
                "SELECT COUNT(*) FROM open_events WHERE recent_item_id IN " +
                "(SELECT id FROM recent_items WHERE extension = 'TXT' COLLATE NOCASE);");
            var txtExpectedSources = await ReadScalarLongAsync(filterDbPath,
                "SELECT COUNT(*) FROM recent_item_sources WHERE recent_item_id IN " +
                "(SELECT id FROM recent_items WHERE extension = 'TXT' COLLATE NOCASE);");
            var txtDeletion = await filterDatabase.DeleteHistoryItemsAsync(
                "", null, new HistoryFilters(Extension: "txt"));
            Assert(txtDeletion.DeletedItems == 2 && txtDeletion.DeletedEvents == txtExpectedEvents &&
                   txtDeletion.DeletedSources == txtExpectedSources,
                "확장자 조건 삭제가 일치하는 항목의 전체 이벤트·수집원을 삭제하지 않았습니다.");
            var afterTxt = await filterDatabase.SearchAsync(string.Empty, null);
            Assert(afterTxt.Count == 2 && afterTxt.All(item => item.Extension != "TXT") &&
                   (await filterDatabase.SearchAsync("a-file", null)).Count == 0 &&
                   (await filterDatabase.SearchAsync("c-note", null)).Count == 0,
                "확장자 조건 삭제 결과가 일치 항목으로 제한되지 않았습니다.");
            await filterDatabase.UpsertAsync(FilterCandidate(cTarget, "TXT", day1,
                CollectionSource.RecentDocs, RecordConfidence.Estimated, true));
            Assert((await filterDatabase.SearchAsync("c-note", null)).Count == 0,
                "조건 삭제한 항목이 이전 원본 후보로 다시 기록되었습니다.");

            var bExpectedEvents = await ReadScalarLongAsync(filterDbPath,
                "SELECT COUNT(*) FROM open_events WHERE recent_item_id IN " +
                "(SELECT id FROM recent_items WHERE target_path = " +
                $"'{bTarget.Replace("'", "''")}' COLLATE NOCASE);");
            var dateDeletion = await filterDatabase.DeleteHistoryItemsAsync(
                "b-doc", day2Range, new HistoryFilters("pdf", true, folderA));
            Assert(bExpectedEvents == 2 && dateDeletion.DeletedItems == 1 &&
                   dateDeletion.DeletedEvents == bExpectedEvents &&
                   (await filterDatabase.SearchAsync("b-doc", null)).Count == 0 &&
                   (await filterDatabase.SearchAsync("d-data", null)).Count == 1,
                "날짜·검색·필터 삭제가 범위 밖 이벤트를 포함한 항목 전체를 삭제하거나 다른 항목을 삭제했습니다.");

            var folderDeletion = await filterDatabase.DeleteHistoryItemsAsync(
                "", null, new HistoryFilters(Folder: folderB, Exists: false));
            Assert(folderDeletion.DeletedItems == 1 && folderDeletion.DeletedEvents == 1 &&
                   (await filterDatabase.SearchAsync(string.Empty, null)).Count == 0,
                "폴더·존재 상태 필터 삭제가 일치 항목을 삭제하지 않았습니다.");
            var emptyDeletion = await filterDatabase.DeleteHistoryItemsAsync(
                "", null, new HistoryFilters(Extension: "mp4"));
            var finalTombstones = await filterDatabase.GetDeletionTombstonesAsync();
            var finalStats = await filterDatabase.GetStatsAsync();
            var finalDiagnostics = await filterDatabase.GetDiagnosticsAsync();
            Assert(emptyDeletion.DeletedItems == 0 && finalStats.UniqueItems == 0 &&
                   finalStats.TotalOpenCount == 0 && finalDiagnostics.StoredEvents == 0 &&
                   finalDiagnostics.EstimatedEvents == 0 && finalTombstones.Count == 4,
                "삭제 후 빈 기록 상태·통계·재수집 차단 목록이 올바르지 않습니다.");
            Assert(finalTombstones.Any(item => string.Equals(item.TargetPath, aTarget, StringComparison.OrdinalIgnoreCase)) &&
                   finalTombstones.Any(item => string.Equals(item.TargetPath, bTarget, StringComparison.OrdinalIgnoreCase)) &&
                   finalTombstones.Any(item => string.Equals(item.TargetPath, cTarget, StringComparison.OrdinalIgnoreCase)) &&
                   finalTombstones.Any(item => string.Equals(item.TargetPath, dTarget, StringComparison.OrdinalIgnoreCase)),
                "조건 삭제한 항목 경로가 재수집 차단 목록에 모두 기록되지 않았습니다.");
            await AssertFtsIntegrityAsync(filterDbPath);
        }

        var tombstoneMonitorRoot = Path.Combine(testRoot, "deletion-monitor");
        var tombstoneRecentFolder = Path.Combine(tombstoneMonitorRoot, "recent");
        Directory.CreateDirectory(tombstoneRecentFolder);
        var monitorDbPath = Path.Combine(tombstoneMonitorRoot, "findhistory.db");
        var monitoredTarget = Path.Combine(tombstoneMonitorRoot, "candidate.txt");
        var originalTime = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
        var originalCandidate = new RecentItemCandidate(
            monitoredTarget, "candidate.txt", "TXT", "파일",
            Path.Combine(tombstoneMonitorRoot, "candidate.lnk"), originalTime, true);
        await using var tombstoneMonitorDatabase = new RecentDatabase(monitorDbPath);
        await tombstoneMonitorDatabase.InitializeAsync();
        await tombstoneMonitorDatabase.UpsertAsync(originalCandidate);
        var storedCandidate = (await tombstoneMonitorDatabase.SearchAsync("candidate.txt", null)).Single();
        var firstMonitorDeletion =
            await tombstoneMonitorDatabase.DeleteHistoryItemsByIdsAsync([storedCandidate.Id]);

        await using (var oldTombstoneMonitor = new RecentItemsMonitor(
                         tombstoneMonitorDatabase,
                         new ShortcutResolver(),
                         tombstoneRecentFolder,
                         additionalSourceCollector: new FixedHistorySourceCollector([originalCandidate])))
        {
            await oldTombstoneMonitor.StartAsync();
            Assert((await tombstoneMonitorDatabase.SearchAsync("candidate.txt", null)).Count == 0 &&
                   await oldTombstoneMonitor.ScanAsync() == 0,
                "감시기 시작·전체 스캔이 삭제된 항목을 이전 원본 후보로 다시 기록했습니다.");
        }

        var reAddCandidate = originalCandidate with
        {
            LinkWriteTime = firstMonitorDeletion.DeletedUtc.AddTicks(1)
        };
        DateTimeOffset secondMonitorDeletionUtc;
        await using (var reAddMonitor = new RecentItemsMonitor(
                         tombstoneMonitorDatabase,
                         new ShortcutResolver(),
                         tombstoneRecentFolder,
                         additionalSourceCollector: new FixedHistorySourceCollector([reAddCandidate])))
        {
            await reAddMonitor.StartAsync();
            var reAdded = (await tombstoneMonitorDatabase.SearchAsync("candidate.txt", null)).Single();
            Assert(reAdded.OpenCount == 1,
                "감시기가 삭제 시각보다 새로운 열기 기록을 다시 추가하지 않았습니다.");
            var secondDeletion = await tombstoneMonitorDatabase.DeleteHistoryItemsByIdsAsync([reAdded.Id]);
            secondMonitorDeletionUtc = secondDeletion.DeletedUtc;
            await reAddMonitor.ReloadDeletionTombstonesAsync();
            Assert(await reAddMonitor.ScanAsync() == 0 &&
                   (await tombstoneMonitorDatabase.SearchAsync("candidate.txt", null)).Count == 0,
                "실행 중 삭제 후 재수집 차단 목록을 다시 읽은 감시기가 삭제된 항목을 다시 기록했습니다.");
        }

        var newerCandidate = originalCandidate with
        {
            LinkWriteTime = secondMonitorDeletionUtc.AddMinutes(1)
        };
        await using (var newerMonitor = new RecentItemsMonitor(
                         tombstoneMonitorDatabase,
                         new ShortcutResolver(),
                         tombstoneRecentFolder,
                         additionalSourceCollector: new FixedHistorySourceCollector([newerCandidate])))
        {
            await newerMonitor.StartAsync();
            var reAddedAgain = (await tombstoneMonitorDatabase.SearchAsync("candidate.txt", null)).Single();
            Assert(reAddedAgain.OpenCount == 1 &&
                   reAddedAgain.Source == CollectionSource.Recent,
                "삭제 후 실제로 더 새로운 열기 기록을 감시기가 다시 수집하지 못했습니다.");
        }
    }

    {
        var retentionRoot = Path.Combine(testRoot, "history-retention");
        Directory.CreateDirectory(retentionRoot);
        var retentionClock = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        static RecentItemCandidate RetentionCandidate(string root, string name, DateTimeOffset time,
            CollectionSource source = CollectionSource.Recent) =>
            new(Path.Combine(root, name), name, "TXT", "파일",
                Path.Combine(root, name + ".lnk"), time, true, source, RecordConfidence.Exact);
        var retentionDbPath = Path.Combine(retentionRoot, "findhistory.db");
        await using (var retentionDatabase = new RecentDatabase(retentionDbPath))
        {
            await retentionDatabase.InitializeAsync();
            var cutoff = new DateTimeOffset(2026, 2, 1, 9, 0, 0, TimeSpan.Zero);
            var oldTime = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
            await retentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "old-alpha.txt", oldTime));
            await retentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "old-alpha.txt", oldTime.AddHours(1)));
            await retentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "cutoff-keep.txt", cutoff));
            await retentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "recent-keep.txt",
                new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)));
            await AssertThrowsAsync(
                () => retentionDatabase.DeleteHistoryForRetentionAsync(null, 0, retentionClock),
                "기간·개수 제한 없는 자동 보존 삭제가 거부되지 않았습니다.");
            await AssertThrowsAsync(
                () => retentionDatabase.DeleteHistoryForRetentionAsync(null, -1, retentionClock),
                "음수 자동 보존 항목 제한이 거부되지 않았습니다.");
            var ageResult = await retentionDatabase.DeleteHistoryForRetentionAsync(cutoff, 0, retentionClock);
            Assert(ageResult.DeletedItems == 1 && ageResult.DeletedEvents == 2 &&
                   ageResult.DeletedSources == 1 && ageResult.DeletedUtc == retentionClock,
                "자동 보존 기간 삭제 결과가 대상 항목의 전체 이벤트·수집원과 다릅니다.");
            Assert((await retentionDatabase.SearchAsync("old-alpha", null)).Count == 0 &&
                   (await retentionDatabase.SearchAsync("cutoff-keep", null)).Count == 1 &&
                   (await retentionDatabase.SearchAsync("recent-keep", null)).Count == 1,
                "자동 보존 기간 삭제가 경계 시각 이하만 삭제하지 않았습니다.");
            var retentionTombstones = await retentionDatabase.GetDeletionTombstonesAsync();
            Assert(retentionTombstones.Count == 1 &&
                   retentionTombstones[0].DeletedUtc == retentionClock &&
                   string.Equals(retentionTombstones[0].TargetPath,
                       Path.Combine(retentionRoot, "old-alpha.txt"), StringComparison.OrdinalIgnoreCase),
                "자동 보존으로 삭제한 항목의 재수집 차단 정보가 기록되지 않았습니다.");
            await retentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "old-alpha.txt", oldTime.AddHours(1)));
            Assert((await retentionDatabase.SearchAsync("old-alpha", null)).Count == 0,
                "자동 보존으로 삭제한 항목이 이전 원본 후보로 다시 기록되었습니다.");
            await retentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "old-alpha.txt",
                retentionClock.AddMinutes(1)));
            Assert((await retentionDatabase.SearchAsync("old-alpha", null)).Count == 1,
                "자동 보존으로 삭제한 항목의 새로운 열기 기록이 다시 추가되지 않았습니다.");
            await AssertFtsIntegrityAsync(retentionDbPath);
        }

        var countRetentionPath = Path.Combine(retentionRoot, "count", "findhistory.db");
        Directory.CreateDirectory(Path.GetDirectoryName(countRetentionPath)!);
        await using (var countRetentionDatabase = new RecentDatabase(countRetentionPath))
        {
            await countRetentionDatabase.InitializeAsync();
            var baseTime = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
            await countRetentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "newest.txt", baseTime.AddDays(3)));
            await countRetentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "middle.txt", baseTime.AddDays(2)));
            await countRetentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "tie-first.txt", baseTime.AddDays(1)));
            await countRetentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "tie-second.txt", baseTime.AddDays(1)));
            await countRetentionDatabase.UpsertAsync(RetentionCandidate(retentionRoot, "oldest.txt", baseTime));
            var countResult = await countRetentionDatabase.DeleteHistoryForRetentionAsync(null, 3, retentionClock);
            var countRemaining = await countRetentionDatabase.SearchAsync(string.Empty, null);
            Assert(countResult.DeletedItems == 2 && countResult.DeletedEvents == 2 &&
                   countRemaining.Count == 3 &&
                   countRemaining.Any(item => item.DisplayName == "newest.txt") &&
                   countRemaining.Any(item => item.DisplayName == "middle.txt") &&
                   countRemaining.Any(item => item.DisplayName == "tie-second.txt") &&
                   countRemaining.All(item => item.DisplayName is not ("oldest.txt" or "tie-first.txt")),
                "자동 보존 개수 삭제가 최신 기록과 ID 동률 순서를 유지하지 않았습니다.");
            await AssertFtsIntegrityAsync(countRetentionPath);
        }

        var serviceRoot = Path.Combine(testRoot, "auto-retention");
        Directory.CreateDirectory(serviceRoot);
        var serviceDbPath = Path.Combine(serviceRoot, "findhistory.db");
        var serviceSettingsPath = Path.Combine(serviceRoot, "settings.json");
        var serviceSettings = new AppSettingsService(serviceSettingsPath);
        var serviceLogger = new AppLogService(Path.Combine(serviceRoot, "logs"));
        var fixedZone = TimeZoneInfo.CreateCustomTimeZone("FH-Fixed+9", TimeSpan.FromHours(9),
            "FH-Fixed+9", "FH-Fixed+9");
        var serviceNow = new DateTimeOffset(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);
        await using (var serviceDatabase = new RecentDatabase(serviceDbPath))
        {
            await serviceDatabase.InitializeAsync();
            await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "keep-today.txt", serviceNow));
            await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "keep-boundary.txt",
                new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero)));
            await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "drop-old.txt",
                new DateTimeOffset(2026, 12, 13, 14, 59, 59, TimeSpan.Zero)));
            var prunedResults = new List<HistoryDeletionResult>();
            await using (var retentionService = new AutoRetentionService(
                             serviceDatabase, serviceSettings, serviceLogger, () => serviceNow, fixedZone))
            {
                retentionService.HistoryPruned += (_, result) => prunedResults.Add(result);
                Assert(await retentionService.CheckAsync() is null && prunedResults.Count == 0,
                    "꺼진 자동 보존이 기록을 정리했습니다.");
                serviceSettings.SetAutoRetention(true, 3, 0);
                var firstPrune = await retentionService.CheckAsync();
                Assert(firstPrune is { DeletedItems: 1, DeletedEvents: 1 } &&
                       prunedResults.Count == 1 && firstPrune.DeletedUtc == serviceNow,
                    "자동 보존 기간 정리가 로컬 날짜 경계와 삭제 시각을 올바르게 적용하지 않았습니다.");
                Assert((await serviceDatabase.SearchAsync("drop-old", null)).Count == 0 &&
                       (await serviceDatabase.SearchAsync("keep-boundary", null)).Count == 1 &&
                       (await serviceDatabase.SearchAsync("keep-today", null)).Count == 1,
                    "자동 보존 기간 정리가 기준 밖/경계 항목을 잘못 처리했습니다.");
                prunedResults.Clear();
                var secondPrune = await retentionService.CheckAsync();
                Assert(secondPrune is { DeletedItems: 0 } && prunedResults.Count == 0,
                    "자동 보존 재점검이 정리할 항목이 없는데도 이벤트를 보내거나 삭제했습니다.");
                await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "drop-old.txt",
                    new DateTimeOffset(2026, 12, 13, 14, 59, 59, TimeSpan.Zero)));
                Assert((await serviceDatabase.SearchAsync("drop-old", null)).Count == 0,
                    "자동 보존으로 삭제한 항목이 이전 원본 후보로 다시 기록되었습니다.");
                await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "drop-old.txt",
                    serviceNow.AddMinutes(1)));
                Assert((await serviceDatabase.SearchAsync("drop-old", null)).Count == 1,
                    "자동 보존 후 새로운 열기 기록이 다시 추가되지 않았습니다.");

                serviceSettings.SetAutoRetention(true, 0, 2);
                prunedResults.Clear();
                var countPrune = await retentionService.CheckAsync();
                Assert(countPrune is { DeletedItems: 1 } && prunedResults.Count == 1 &&
                       (await serviceDatabase.SearchAsync("keep-boundary", null)).Count == 0 &&
                       (await serviceDatabase.SearchAsync("keep-today", null)).Count == 1 &&
                       (await serviceDatabase.SearchAsync("drop-old", null)).Count == 1,
                    "자동 보존 개수 정리가 최신 항목 유지 규칙으로 동작하지 않았습니다.");

                await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "brand-new.txt",
                    serviceNow.AddHours(2)));
                await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "very-old.txt",
                    new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));
                serviceSettings.SetAutoRetention(true, 1, 1);
                prunedResults.Clear();
                var combinedPrune = await retentionService.CheckAsync();
                var combinedRemaining = await serviceDatabase.SearchAsync(string.Empty, null);
                Assert(combinedPrune is { DeletedItems: 3 } && prunedResults.Count == 1 &&
                       combinedRemaining is [{ DisplayName: "brand-new.txt" }],
                    "자동 보존 기간·개수 결합 정리가 합집합 기준으로 삭제하지 않았습니다. " +
                    $"(deleted={combinedPrune?.DeletedItems}, events={prunedResults.Count}, " +
                    $"remaining={string.Join(",", combinedRemaining.Select(item => item.DisplayName))})");

                await serviceDatabase.UpsertAsync(RetentionCandidate(serviceRoot, "startup-old.txt",
                    new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));
                serviceSettings.SetAutoRetention(true, 1, 0);
                retentionService.Start();
                await WaitUntilAsync(
                    async () => (await serviceDatabase.SearchAsync("startup-old", null)).Count == 0,
                    TimeSpan.FromSeconds(5));
                retentionService.Start();
                await retentionService.DisposeAsync();
                await AssertThrowsAsync(() => retentionService.CheckAsync(),
                    "종료된 자동 보존이 검사를 허용했습니다.");
            }
            var logText = string.Join(Environment.NewLine,
                Directory.EnumerateFiles(serviceLogger.LogDirectory, "*.log").Select(File.ReadAllText));
            Assert(logText.Contains("Automatic history retention pruned", StringComparison.Ordinal) &&
                   !logText.Contains(serviceRoot, StringComparison.OrdinalIgnoreCase),
                "자동 보존 로그가 정리 건수를 남기지 않거나 로컬 경로를 기록했습니다.");
        }
    }

    {
        var encryptionRoot = Path.Combine(testRoot, "db-encryption");
        Directory.CreateDirectory(encryptionRoot);
        var keyRoundtripDatabase = Path.Combine(encryptionRoot, "key-roundtrip.db");
        var keyPassword = DatabaseKeyFile.CreatePassword();
        Assert(keyPassword.Length >= 32 && !DatabaseKeyFile.Exists(keyRoundtripDatabase),
            "DB 암호화 키 생성 또는 초기 상태가 올바르지 않습니다.");
        DatabaseKeyFile.Save(keyRoundtripDatabase, keyPassword);
        Assert(DatabaseKeyFile.Exists(keyRoundtripDatabase) &&
               DatabaseKeyFile.Load(keyRoundtripDatabase) == keyPassword,
            "DPAPI 보호 DB 암호화 키 저장·복원이 동작하지 않았습니다.");
        var keyFileText = await File.ReadAllTextAsync(DatabaseKeyFile.GetKeyPath(keyRoundtripDatabase));
        Assert(!keyFileText.Contains(keyPassword, StringComparison.Ordinal) &&
               keyFileText.StartsWith("FindHistory.Key.v1", StringComparison.Ordinal),
            "DB 암호화 키 파일에 평문 키가 저장되었습니다.");
        var corruptKeyDatabase = Path.Combine(encryptionRoot, "corrupt-key.db");
        await File.WriteAllTextAsync(DatabaseKeyFile.GetKeyPath(corruptKeyDatabase),
            "FindHistory.Key.v1\nnot-base64!");
        await AssertThrowsAsync(() => Task.Run(() => DatabaseKeyFile.Load(corruptKeyDatabase)),
            "손상된 DB 암호화 키 파일을 해독하지 못했습니다.");
        await File.WriteAllTextAsync(DatabaseKeyFile.GetKeyPath(corruptKeyDatabase), "wrong\nabcd");
        await AssertThrowsAsync(() => Task.Run(() => DatabaseKeyFile.Load(corruptKeyDatabase)),
            "형식이 잘못된 DB 암호화 키 파일을 거부하지 않았습니다.");

        static RecentItemCandidate EncryptionCandidate(string root, string name, DateTimeOffset time,
            CollectionSource source = CollectionSource.Recent) =>
            new(Path.Combine(root, name), name, Path.GetExtension(name).TrimStart('.').ToUpperInvariant(),
                "파일", Path.Combine(root, name + ".lnk"), time, true, source,
                source == CollectionSource.Recent ? RecordConfidence.Exact : RecordConfidence.Estimated);
        var encryptionDbPath = Path.Combine(encryptionRoot, "findhistory.db");
        var backupPlainPath = Path.Combine(encryptionRoot, "plain-before-encryption.fhbackup");
        var backupEncryptedPath = Path.Combine(encryptionRoot, "encrypted-backup.fhbackup");
        var movedEncryptedPath = Path.Combine(encryptionRoot, "moved", "findhistory.db");
        Directory.CreateDirectory(Path.GetDirectoryName(movedEncryptedPath)!);
        var encryptionTime = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        await using (var encryptionDatabase = new RecentDatabase(encryptionDbPath))
        {
            await encryptionDatabase.InitializeAsync();
            Assert(!encryptionDatabase.IsEncrypted && await ReadHeaderAsync(encryptionDbPath) == "SQLite format 3\0",
                "새 DB가 기본 평문 형식이 아닙니다.");
            await encryptionDatabase.UpsertAsync(
                EncryptionCandidate(encryptionRoot, "encrypted-alpha.txt", encryptionTime));
            await encryptionDatabase.UpsertAsync(
                EncryptionCandidate(encryptionRoot, "encrypted-alpha.txt", encryptionTime.AddHours(1),
                    CollectionSource.JumpList));
            await encryptionDatabase.UpsertAsync(
                EncryptionCandidate(encryptionRoot, "encrypted-beta.pdf", encryptionTime.AddMinutes(30)));
            var statsBeforeEncryption = await encryptionDatabase.GetStatsAsync();
            var diagnosticsBeforeEncryption = await encryptionDatabase.GetDiagnosticsAsync();
            await encryptionDatabase.BackupToAsync(backupPlainPath);
            Assert(await ReadHeaderAsync(backupPlainPath) == "SQLite format 3\0",
                "암호화 전 평문 백업 헤더가 올바르지 않습니다.");

            await encryptionDatabase.EnableEncryptionAsync();
            Assert(encryptionDatabase.IsEncrypted && DatabaseKeyFile.Exists(encryptionDbPath),
                "DB 암호화를 켠 뒤 상태 또는 키 파일이 올바르지 않습니다.");
            var encryptedIntegrity = await encryptionDatabase.CheckIntegrityAsync();
            Assert(encryptedIntegrity is
                   { QuickCheckPassed: true, SearchIndexPassed: true, IsEncrypted: true,
                     KeyFilePresent: true, SchemaVersion: 7 },
                "암호화된 DB의 무결성·키 파일 상태가 올바르지 않습니다.");
            Assert(await encryptionDatabase.RebuildSearchIndexAsync() == 2 &&
                   await encryptionDatabase.CheckIntegrityAsync() is
                       { QuickCheckPassed: true, SearchIndexPassed: true, IsEncrypted: true,
                         KeyFilePresent: true } &&
                   (await encryptionDatabase.SearchAsync("encrypted-alpha", null)).Count == 1,
                "암호화된 DB의 검색 인덱스 재구축 또는 검색이 올바르지 않습니다.");
            var encryptedHeader = await ReadHeaderAsync(encryptionDbPath);
            Assert(encryptedHeader != "SQLite format 3\0",
                "DB 암호화를 켠 뒤 파일이 여전히 평문 SQLite 헤더입니다.");
            var activePassword = DatabaseKeyFile.Load(encryptionDbPath);
            await AssertThrowsAsync(async () =>
            {
                await using var rawConnection = new SqliteConnection(
                    $"Data Source={encryptionDbPath};Pooling=False");
                await rawConnection.OpenAsync();
                await using var rawCommand = rawConnection.CreateCommand();
                rawCommand.CommandText = "SELECT COUNT(*) FROM recent_items;";
                await rawCommand.ExecuteScalarAsync();
            }, "암호화된 DB가 키 없이 읽혔습니다.");
            Assert(await encryptionDatabase.GetStatsAsync() == statsBeforeEncryption &&
                   await encryptionDatabase.GetDiagnosticsAsync() == diagnosticsBeforeEncryption,
                "DB 암호화 전후 통계가 달라졌습니다.");
            Assert((await encryptionDatabase.SearchAsync("encrypted-alpha", null)).Count == 1 &&
                   (await encryptionDatabase.SearchAsync("encrypted-beta", null)).Count == 1,
                "DB 암호화 후 검색이 동작하지 않습니다.");
            await AssertFtsIntegrityAsync(encryptionDbPath, activePassword);
            var encryptedCsvPath = Path.Combine(encryptionRoot, "encrypted-export.csv");
            var encryptedJsonPath = Path.Combine(encryptionRoot, "encrypted-export.json");
            await encryptionDatabase.ExportToAsync(encryptedCsvPath, "csv");
            await encryptionDatabase.ExportSearchToAsync(encryptedJsonPath, "json", "encrypted-alpha", null);
            Assert(File.ReadAllText(encryptedCsvPath).Contains("encrypted-alpha.txt", StringComparison.Ordinal) &&
                   (await ReadExportItemsAsync(encryptedJsonPath)).Length == 1,
                "암호화된 DB의 CSV·JSON 내보내기가 동작하지 않습니다.");
            await encryptionDatabase.BackupToAsync(backupEncryptedPath);
            Assert(await ReadHeaderAsync(backupEncryptedPath) != "SQLite format 3\0",
                "암호화된 DB의 백업이 평문으로 저장되었습니다.");
            await encryptionDatabase.CompactAsync(encryptionDbPath);
            Assert(encryptionDatabase.IsEncrypted && DatabaseKeyFile.Exists(encryptionDbPath) &&
                   (await encryptionDatabase.SearchAsync("encrypted-beta", null)).Count == 1,
                "암호화된 DB 공간 정리 후 상태 또는 검색이 손상되었습니다.");
            await AssertFtsIntegrityAsync(encryptionDbPath, activePassword);

            await encryptionDatabase.UpsertAsync(
                EncryptionCandidate(encryptionRoot, "encrypted-after-backup.txt", encryptionTime.AddHours(2)));
            var encryptedSafetyPath = await encryptionDatabase.RestoreFromAsync(backupEncryptedPath);
            Assert(File.Exists(encryptedSafetyPath) && encryptionDatabase.IsEncrypted &&
                   DatabaseKeyFile.Exists(encryptionDbPath) &&
                   await ReadHeaderAsync(encryptionDbPath) != "SQLite format 3\0",
                "암호화 백업 복원 후 암호화 상태가 유지되지 않았습니다.");
            Assert((await encryptionDatabase.SearchAsync("encrypted-after-backup", null)).Count == 0 &&
                   (await encryptionDatabase.SearchAsync("encrypted-alpha", null)).Count == 1,
                "암호화 백업 복원이 데이터를 원래 상태로 되돌리지 않았습니다.");
            await AssertFtsIntegrityAsync(encryptionDbPath, activePassword);

            await encryptionDatabase.UpsertAsync(
                EncryptionCandidate(encryptionRoot, "encrypted-after-plain-backup.txt",
                    encryptionTime.AddHours(3)));
            var plainIntoSafetyPath = await encryptionDatabase.RestoreFromAsync(backupPlainPath);
            Assert(File.Exists(plainIntoSafetyPath) && encryptionDatabase.IsEncrypted &&
                   DatabaseKeyFile.Exists(encryptionDbPath) &&
                   await ReadHeaderAsync(encryptionDbPath) != "SQLite format 3\0",
                "평문 백업을 암호화 DB로 복원했을 때 DB가 다시 암호화되지 않았습니다.");
            Assert((await encryptionDatabase.SearchAsync("encrypted-after-plain-backup", null)).Count == 0 &&
                   (await encryptionDatabase.SearchAsync("encrypted-beta", null)).Count == 1 &&
                   (await encryptionDatabase.GetDiagnosticsAsync()).StoredEvents == 3,
                "평문 백업을 암호화 DB로 복원한 데이터가 올바르지 않습니다.");
            await AssertFtsIntegrityAsync(encryptionDbPath, activePassword);

            var encryptionPreviousRemoved = await encryptionDatabase.MoveToAsync(movedEncryptedPath);
            Assert(encryptionPreviousRemoved && encryptionDatabase.IsEncrypted &&
                   File.Exists(movedEncryptedPath) &&
                   DatabaseKeyFile.Exists(movedEncryptedPath) &&
                   !File.Exists(encryptionDbPath) && !DatabaseKeyFile.Exists(encryptionDbPath),
                "암호화 DB 이동이 본문·키 파일을 함께 이동하지 못했습니다.");
            Assert(await ReadHeaderAsync(movedEncryptedPath) != "SQLite format 3\0",
                "이동한 암호화 DB가 평문으로 변했습니다.");
        }

        var missingKeyDatabasePath = Path.Combine(encryptionRoot, "missing-key.db");
        File.Copy(movedEncryptedPath, missingKeyDatabasePath);
        await using (var missingKeyDatabase = new RecentDatabase(missingKeyDatabasePath))
        {
            await AssertThrowsAsync(() => missingKeyDatabase.InitializeAsync(),
                "키 파일 없는 암호화 DB 열기가 실패하지 않았습니다.");
        }

        await using (var reopenedEncryptedDatabase = new RecentDatabase(movedEncryptedPath))
        {
            await reopenedEncryptedDatabase.InitializeAsync();
            Assert(reopenedEncryptedDatabase.IsEncrypted &&
                   (await reopenedEncryptedDatabase.SearchAsync("encrypted-alpha", null)).Count == 1,
                "암호화 DB를 다시 열어 검색하지 못했습니다.");
            await AssertFtsIntegrityAsync(movedEncryptedPath,
                DatabaseKeyFile.Load(movedEncryptedPath));

            var autoEncryptionSettings =
                new AppSettingsService(Path.Combine(encryptionRoot, "as.json"));
            autoEncryptionSettings.SetAutoBackup(true, 2);
            var autoEncryptionDirectory = Path.Combine(encryptionRoot, "ab");
            await using (var encryptedAutoBackup = new AutoBackupService(
                             reopenedEncryptedDatabase, autoEncryptionSettings, logger,
                             autoEncryptionDirectory, () => encryptionTime))
            {
                await encryptedAutoBackup.CheckAsync();
                var encryptedAutoBackupFile =
                    Directory.GetFiles(autoEncryptionDirectory, "*.fhbackup").Single();
                Assert(await ReadHeaderAsync(encryptedAutoBackupFile) != "SQLite format 3\0",
                    "자동 백업이 암호화된 DB를 평문으로 저장했습니다.");
            }

            var failedEncryptedMovePath = Path.Combine(encryptionRoot, "failed-encrypted-move",
                "findhistory.db");
            Directory.CreateDirectory(Path.GetDirectoryName(failedEncryptedMovePath)!);
            await AssertThrowsAsync(() => reopenedEncryptedDatabase.MoveToAsync(
                    failedEncryptedMovePath, _ => throw new IOException("설정 저장 실패")),
                "암호화 DB 이동의 설정 저장 실패가 전파되지 않았습니다.");
            Assert(!File.Exists(failedEncryptedMovePath) &&
                   !DatabaseKeyFile.Exists(failedEncryptedMovePath) &&
                   File.Exists(movedEncryptedPath) && DatabaseKeyFile.Exists(movedEncryptedPath) &&
                   reopenedEncryptedDatabase.IsEncrypted &&
                   (await reopenedEncryptedDatabase.SearchAsync("encrypted-alpha", null)).Count == 1,
                "암호화 DB 이동 실패 후 원본·키 파일이 손상되었거나 대상 키 파일이 남았습니다.");

            var plaintextSecondPath = Path.Combine(encryptionRoot, "plain-second.db");
            await using (var plaintextSecond = new RecentDatabase(plaintextSecondPath))
            {
                await plaintextSecond.InitializeAsync();
                await plaintextSecond.UpsertAsync(
                    EncryptionCandidate(encryptionRoot, "plain-second.txt", encryptionTime));
            }
            await reopenedEncryptedDatabase.UseAsync(plaintextSecondPath);
            Assert(!reopenedEncryptedDatabase.IsEncrypted &&
                   (await reopenedEncryptedDatabase.SearchAsync("plain-second", null)).Count == 1,
                "암호화 DB에서 평문 DB로 전환하지 못했습니다.");
            await AssertThrowsAsync(() => reopenedEncryptedDatabase.RestoreFromAsync(backupEncryptedPath),
                "평문 DB에서 암호화 백업 복원이 거부되지 않았습니다.");
            Assert(!reopenedEncryptedDatabase.IsEncrypted &&
                   (await reopenedEncryptedDatabase.SearchAsync("plain-second", null)).Count == 1,
                "거부된 암호화 백업 복원이 평문 DB를 변경했습니다.");
            await reopenedEncryptedDatabase.UseAsync(movedEncryptedPath);
            Assert(reopenedEncryptedDatabase.IsEncrypted &&
                   (await reopenedEncryptedDatabase.SearchAsync("encrypted-alpha", null)).Count == 1,
                "평문 DB에서 암호화 DB로 다시 전환하지 못했습니다.");

            await reopenedEncryptedDatabase.DisableEncryptionAsync();
            Assert(!reopenedEncryptedDatabase.IsEncrypted &&
                   !DatabaseKeyFile.Exists(movedEncryptedPath) &&
                   await ReadHeaderAsync(movedEncryptedPath) == "SQLite format 3\0" &&
                   (await reopenedEncryptedDatabase.SearchAsync("encrypted-alpha", null)).Count == 1 &&
                   (await reopenedEncryptedDatabase.SearchAsync("encrypted-beta", null)).Count == 1,
                "DB 암호화 해제 후 평문 DB·키 정리·검색이 올바르지 않습니다.");
            Assert((await reopenedEncryptedDatabase.GetDiagnosticsAsync()).StoredEvents == 3,
                "DB 암호화 해제 후 이벤트 통계가 달라졌습니다.");
            await AssertFtsIntegrityAsync(movedEncryptedPath);
            await reopenedEncryptedDatabase.ExportToAsync(
                Path.Combine(encryptionRoot, "plain-after-decrypt.json"), "json");
        }
        await using (var reopenedPlainDatabase = new RecentDatabase(movedEncryptedPath))
        {
            await reopenedPlainDatabase.InitializeAsync();
            Assert(!reopenedPlainDatabase.IsEncrypted &&
                   (await reopenedPlainDatabase.SearchAsync("encrypted-beta", null)).Count == 1,
                "암호화 해제한 DB를 다시 열지 못했습니다.");
            await AssertThrowsAsync(() => reopenedPlainDatabase.RestoreFromAsync(backupEncryptedPath),
                "암호화 키가 삭제된 평문 DB에서 암호화 백업 복원이 거부되지 않았습니다.");
        }
    }

    {
        var pagingRoot = Path.Combine(testRoot, "search-paging");
        Directory.CreateDirectory(pagingRoot);
        var pagingDbPath = Path.Combine(pagingRoot, "findhistory.db");
        var pagingBase = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        RecentItemCandidate PageCandidate(string name, DateTimeOffset time, string extension = "TXT",
            CollectionSource source = CollectionSource.Recent, RecordConfidence confidence = RecordConfidence.Exact) =>
            new(Path.Combine(pagingRoot, name), name, extension, "파일",
                Path.Combine(pagingRoot, name + ".lnk"), time, true, source, confidence);
        await using (var pagingDatabase = new RecentDatabase(pagingDbPath))
        {
            await pagingDatabase.InitializeAsync();
            await pagingDatabase.UpsertManyAsync(
            [
                PageCandidate("page-a.txt", pagingBase.AddMinutes(6)),
                PageCandidate("page-b.txt", pagingBase.AddMinutes(5)),
                PageCandidate("page-c.pdf", pagingBase.AddMinutes(4), "PDF"),
                PageCandidate("page-d.txt", pagingBase.AddMinutes(3)),
                PageCandidate("page-e.txt", pagingBase.AddMinutes(3)),
                PageCandidate("page-f.pdf", pagingBase.AddMinutes(2), "PDF"),
                PageCandidate("page-g.txt", pagingBase.AddMinutes(1))
            ]);
            await AssertThrowsAsync(
                () => pagingDatabase.SearchPageAsync(string.Empty, null, pageSize: 0),
                "0 페이지 크기를 거부하지 않았습니다.");
            await AssertThrowsAsync(
                () => pagingDatabase.SearchPageAsync(string.Empty, null, pageSize: 5001),
                "최대 페이지 크기를 넘는 값을 거부하지 않았습니다.");

            var firstPage = await pagingDatabase.SearchPageAsync(string.Empty, null, pageSize: 3);
            Assert(firstPage is { TotalMatches: 7, HasNext: true } &&
                   firstPage.Items.Select(item => item.DisplayName)
                       .SequenceEqual(["page-a.txt", "page-b.txt", "page-c.pdf"]) &&
                   firstPage.NextCursor is { } firstCursor &&
                   firstCursor.Id == firstPage.Items[^1].Id &&
                   firstCursor.LastSeen == firstPage.Items[^1].LastSeen,
                "첫 검색 페이지의 정렬·전체 수·다음 커서가 올바르지 않습니다.");
            var secondPage = await pagingDatabase.SearchPageAsync(string.Empty, null, 3, firstPage.NextCursor);
            Assert(secondPage is { TotalMatches: 7, HasNext: true } &&
                   secondPage.Items.Select(item => item.DisplayName)
                       .SequenceEqual(["page-d.txt", "page-e.txt", "page-f.pdf"]),
                "동률 시각 항목을 포함한 두 번째 페이지 순서가 올바르지 않습니다.");
            var thirdPage = await pagingDatabase.SearchPageAsync(string.Empty, null, 3, secondPage.NextCursor);
            Assert(thirdPage is { TotalMatches: 7, HasNext: false, NextCursor: null } &&
                   thirdPage.Items.Select(item => item.DisplayName).SequenceEqual(["page-g.txt"]),
                "마지막 검색 페이지의 다음 페이지 여부가 올바르지 않습니다.");
            var beyondPage = await pagingDatabase.SearchPageAsync(string.Empty, null, 3, thirdPage.NextCursor ??
                new SearchPageCursor(thirdPage.Items[0].LastSeen, thirdPage.Items[0].Id));
            Assert(beyondPage.Items.Count == 0 && beyondPage.TotalMatches == 7 && !beyondPage.HasNext,
                "마지막 커서 이후 페이지가 빈 결과로 처리되지 않았습니다.");

            var filteredPage = await pagingDatabase.SearchPageAsync(string.Empty, null, 2,
                filters: new HistoryFilters(Extension: "pdf"));
            Assert(filteredPage.TotalMatches == 2 && filteredPage.Items.Count == 2 && !filteredPage.HasNext &&
                   filteredPage.Items.All(item => item.Extension == "PDF"),
                "필터 검색 페이지의 전체 일치 수가 올바르지 않습니다.");
            var missingPage = await pagingDatabase.SearchPageAsync("page-definitely-missing", null, 2);
            Assert(missingPage.TotalMatches == 0 && missingPage.Items.Count == 0 &&
                   !missingPage.HasNext && missingPage.NextCursor is null,
                "결과 없는 검색 페이지의 전체 수·커서가 올바르지 않습니다.");

            await pagingDatabase.UpsertAsync(PageCandidate("page-new.txt", pagingBase.AddMinutes(10)));
            var pageAfterInsert = await pagingDatabase.SearchPageAsync(string.Empty, null, 3, firstPage.NextCursor);
            Assert(pageAfterInsert.TotalMatches == 8 && pageAfterInsert.HasNext &&
                   pageAfterInsert.Items.Select(item => item.DisplayName)
                       .SequenceEqual(["page-d.txt", "page-e.txt", "page-f.pdf"]),
                "페이지 사이 새 항목 추가가 기존 커서 페이지를 중복·누락시켰습니다.");
            await AssertFtsIntegrityAsync(pagingDbPath);
        }

        var rangePagingPath = Path.Combine(pagingRoot, "range", "findhistory.db");
        Directory.CreateDirectory(Path.GetDirectoryName(rangePagingPath)!);
        await using (var rangePagingDatabase = new RecentDatabase(rangePagingPath))
        {
            await rangePagingDatabase.InitializeAsync();
            var rangeStart = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
            var rangeEnd = rangeStart.AddDays(1);
            await rangePagingDatabase.UpsertAsync(PageCandidate("range-a.txt", rangeStart.AddHours(1)));
            await rangePagingDatabase.UpsertAsync(PageCandidate("range-a.txt", rangeStart.AddHours(5),
                source: CollectionSource.JumpList, confidence: RecordConfidence.Estimated));
            await rangePagingDatabase.UpsertAsync(PageCandidate("range-b.pdf", rangeStart.AddHours(3)));
            await rangePagingDatabase.UpsertAsync(PageCandidate("range-out.txt", rangeStart.AddDays(2)));
            var range = new HistoryDateRange(rangeStart, rangeEnd, "페이지 기간");
            var rangeFirst = await rangePagingDatabase.SearchPageAsync(string.Empty, range, 1);
            var rangeSecond = await rangePagingDatabase.SearchPageAsync(string.Empty, range, 1, rangeFirst.NextCursor);
            var rangeAll = await rangePagingDatabase.SearchPageAsync(string.Empty, range, 5);
            Assert(rangeFirst is { TotalMatches: 2, TotalRangeOpenCount: 3, ContainsEstimated: true, HasNext: true } &&
                   rangeFirst.Items[0].DisplayName == "range-a.txt" &&
                   rangeSecond is { TotalMatches: 2, TotalRangeOpenCount: 3, ContainsEstimated: true, HasNext: false } &&
                   rangeSecond.Items[0].DisplayName == "range-b.pdf" &&
                   rangeAll is { TotalMatches: 2, TotalRangeOpenCount: 3, ContainsEstimated: true, HasNext: false } &&
                   rangeAll.Items.Count == 2,
                "기간 검색 페이지의 전체 일치 수·열기 합계·추정 여부가 올바르지 않습니다.");
            await AssertFtsIntegrityAsync(rangePagingPath);
        }
    }

    {
        var recoveryRoot = Path.Combine(testRoot, "recovery-tools");
        Directory.CreateDirectory(recoveryRoot);
        var recoveryDbPath = Path.Combine(recoveryRoot, "findhistory.db");
        var recoveryTime = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        static RecentItemCandidate RecoveryCandidate(string root, string name, string extension,
            DateTimeOffset time) =>
            new(Path.Combine(root, name), name, extension, "파일",
                Path.Combine(root, name + ".lnk"), time, true);
        await using (var recoveryDatabase = new RecentDatabase(recoveryDbPath))
        {
            await recoveryDatabase.InitializeAsync();
            await recoveryDatabase.UpsertManyAsync(
            [
                RecoveryCandidate(recoveryRoot, "recovery-alpha.txt", "TXT", recoveryTime),
                RecoveryCandidate(recoveryRoot, "recovery-beta.pdf", "PDF", recoveryTime.AddMinutes(1))
            ]);
            var healthyReport = await recoveryDatabase.CheckIntegrityAsync();
            Assert(healthyReport is
                   { QuickCheckPassed: true, QuickCheckMessage: "ok", SearchIndexPassed: true,
                     SearchIndexError: null, IsEncrypted: false, KeyFilePresent: false,
                     SchemaVersion: 7 },
                "정상 DB의 무결성·검색 인덱스 상태가 올바르지 않습니다.");
            Assert((await recoveryDatabase.SearchAsync("recovery-alpha", null)).Count == 1,
                "정상 DB의 검색 인덱스가 항목을 찾지 못했습니다.");
        }

        await using (var corruptConnection = new SqliteConnection(
                         $"Data Source={recoveryDbPath};Pooling=False"))
        {
            await corruptConnection.OpenAsync();
            await using var corruptCommand = corruptConnection.CreateCommand();
            // Remove the delete trigger and drop a row without updating FTS so the index becomes stale.
            corruptCommand.CommandText = """
                DROP TRIGGER recent_items_fts_ad;
                DELETE FROM recent_items WHERE display_name = 'recovery-alpha.txt';
                """;
            await corruptCommand.ExecuteNonQueryAsync();
        }

        await using (var repairDatabase = new RecentDatabase(recoveryDbPath))
        {
            await repairDatabase.InitializeAsync();
            var brokenReport = await repairDatabase.CheckIntegrityAsync();
            Assert(brokenReport is { QuickCheckPassed: true, SearchIndexPassed: false } &&
                   !string.IsNullOrWhiteSpace(brokenReport.SearchIndexError),
                "손상된 검색 인덱스를 무결성 검사가 감지하지 못했습니다.");
            var rebuiltCount = await repairDatabase.RebuildSearchIndexAsync();
            Assert(rebuiltCount == 1,
                "검색 인덱스 재구축이 현재 DB 항목 수를 반환하지 않았습니다.");
            var repairedReport = await repairDatabase.CheckIntegrityAsync();
            Assert(repairedReport is { QuickCheckPassed: true, SearchIndexPassed: true } &&
                   (await repairDatabase.SearchAsync("recovery-beta", null)).Count == 1 &&
                   (await repairDatabase.SearchAsync("recovery-alpha", null)).Count == 0,
                "검색 인덱스 재구축 후 무결성 검사 또는 검색 결과가 올바르지 않습니다.");
            await AssertFtsIntegrityAsync(recoveryDbPath);
        }
    }

    var disposalDatabase = new RecentDatabase(Path.Combine(testRoot, "dispose-race", "findhistory.db"));
    await disposalDatabase.InitializeAsync();
    var pendingReads = Enumerable.Range(0, 32)
        .Select(async _ =>
        {
            try
            {
                await disposalDatabase.SearchAsync(string.Empty, null);
            }
            catch (ObjectDisposedException)
            {
                // 종료와 겹친 대기 작업은 명확한 disposed 결과를 반환할 수 있다.
            }
        })
        .ToArray();
    await disposalDatabase.DisposeAsync();
    await Task.WhenAll(pendingReads);
    await AssertThrowsAsync(() => disposalDatabase.SearchAsync(string.Empty, null),
        "종료된 DB에서 검색을 거부하지 않았습니다.");

    await VerifyLocalizationCoverageAsync(testRoot);
    await AccessibilityTests.RunAsync(testRoot);
    await ResultContextMenuTests.RunAsync();
    await MainLayoutTests.RunAsync();
    await AppLifecycleTests.RunAsync();
    await DialogBehaviorTests.RunAsync();
    await SingleInstanceActivationTests.RunAsync();
    await WindowPlacementTests.RunAsync(testRoot);
    await SettingsTransferTests.RunAsync(testRoot);
    await SettingsImportAutomationTests.RunAsync(testRoot);
    await DatabaseChangeAutomationTests.RunAsync(testRoot);
    await CorruptSettingsRecoveryTests.RunAsync(testRoot);
    await DiagnosticsSaveTests.RunAsync(testRoot);
    await ItemDetailsSaveTests.RunAsync();
    await RecordingResumeNormalizationTests.RunAsync(testRoot);
    await SelectionActionTests.RunAsync(testRoot);
    await RevealTargetTests.RunAsync(testRoot);
    await AutoBackupViewModelTests.RunAsync(testRoot);
    await AutoRetentionStatusTests.RunAsync(testRoot);
    await ExistenceMonitorStatusTests.RunAsync(testRoot);
    await LogPrivacyTests.RunAsync(testRoot);
    await RecentSearchTests.RunAsync(testRoot);
    await UpdateTests.RunAsync(testRoot);
    await HeatmapViewModelTests.RunAsync(testRoot);
    Console.WriteLine("PASS: 히트맵·저장 검색·필터 화면 모델, 기록 삭제·재수집 차단·자동 보존 정책·DB 암호화(DPAPI/SQLCipher)·100만 건 페이징·가상화·로컬 진단·복구 도구·라이트 테마·접근성·접근성 정적 감사·시작 검색창 포커스·필터 초기화 상태·결과 우클릭 메뉴·결과 폴더 제외·제외 폴더 중복 안내·결과 키보드 메뉴·메인 필터 레이아웃·종료 시 창 배치 저장·모니터 변경 보정·대화상자 Esc 닫기·영어 번역 감사·단일 인스턴스 창 활성화·창 위치/크기 기억·설정 내보내기/가져오기·설정 폴더 열기·가져오기 자동 실행·DB 전환 자동 실행·가져오기 창 배치 적용·설정 파일 크기 제한·저장 검색 덮어쓰기·손상된 설정 복구·손상 백업 5개 보관·복구 백업 안내·결과 경로 복사·파일 이름 복사·파일 이름 복사 단축키·DB 경로 복사·검색 지우기·Esc 필터 초기화·F1 단축키 안내·페이지/검색 저장 단축키·파일 상위 폴더 열기·없는 파일 열기 안내·존재 상태 즉시 확인·로그 경로 비식별화·진단 보고서 저장·항목 상세 저장·기록 재개 시각 정규화·최근 검색어 제안·개별 삭제·전체 지우기 확인·자동 백업 상태·즉시 확인·자동 보존 상태·파일 존재 상태 진단·업데이트 확인·다운로드·진행률·취소·릴리스 날짜/크기·SHA-256 검증, 명령 실패·취소·중복 실행, 로그, 저장/복원/필터 내보내기, 검색, 날짜 경계/DST, 활동 집계, 진단, 기존 DB 이관, DB 이동/전환 복구, 설정 장애 복구, 실시간 감시(최근 항목·Jump List·Shell MRU·편집기 상태 DB), 기록 제어, 폴더·프로젝트 그룹화, 존재 상태 갱신, 저장 공간 정리");
}
finally
{
    Directory.Delete(testRoot, recursive: true);
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static async Task<JsonElement[]> ReadExportItemsAsync(string path)
{
    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
    return document.RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToArray();
}

static async Task AssertThrowsAsync(Func<Task> action, string message)
{
    try
    {
        await action();
    }
    catch (Exception)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

static async Task VerifyLocalizationCoverageAsync(string testRoot)
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FindHistory.sln")))
    {
        directory = directory.Parent;
    }

    var previousLanguage = LocalizationManager.Instance.Language;
    LocalizationManager.Instance.SetLanguage("en");
    try
    {
        if (directory is not null)
        {
            var translatedKeys = 0;
            foreach (var path in Directory.EnumerateFiles(directory.FullName, "*.xaml",
                         SearchOption.TopDirectoryOnly))
            {
                var text = await File.ReadAllTextAsync(path);
                foreach (System.Text.RegularExpressions.Match match in
                         System.Text.RegularExpressions.Regex.Matches(text, @"loc:Translate\s+'([^']*)'"))
                {
                    var key = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
                    Assert(LocalizationManager.Instance.Translate(key) != key,
                        $"XAML 문구의 영어 번역이 누락되었습니다: {Path.GetFileName(path)}");
                    translatedKeys++;
                }
            }
            Assert(translatedKeys > 0, "XAML 번역 감사 대상 문구를 찾지 못했습니다.");
        }

        var englishSettings = new AppSettingsService(Path.Combine(testRoot, "english-errors.json"));
        Exception? blankSavedSearchName = null;
        try
        {
            englishSettings.AddSavedSearch(
                new SavedSearch(Guid.NewGuid(), " ", "search", "txt", null, "", null, null, false));
        }
        catch (Exception ex)
        {
            blankSavedSearchName = ex;
        }
        Assert(blankSavedSearchName?.Message.StartsWith("Enter a saved search name.",
                   StringComparison.Ordinal) == true,
            "저장 검색 이름 검증 오류가 영어로 번역되지 않았습니다.");
        Exception? relativeExcludedFolder = null;
        try
        {
            ExcludedFolderPathRules.Normalize(["relative"]);
        }
        catch (Exception ex)
        {
            relativeExcludedFolder = ex;
        }
        Assert(relativeExcludedFolder?.Message.StartsWith(
                   "Excluded folders must be absolute paths.", StringComparison.Ordinal) == true,
            "제외 폴더 검증 오류가 영어로 번역되지 않았습니다.");
        Exception? invalidFolderFilter = null;
        await using (var englishDatabase = new RecentDatabase(Path.Combine(testRoot, "english-errors.db")))
        {
            await englishDatabase.InitializeAsync();
            try
            {
                await englishDatabase.SearchWithStatsAsync("test", null,
                    filters: new HistoryFilters(Folder: "invalid\0folder"));
            }
            catch (Exception ex)
            {
                invalidFolderFilter = ex;
            }
        }
        Assert(invalidFolderFilter?.Message.StartsWith(
                   "The folder filter path is invalid.", StringComparison.Ordinal) == true,
            "폴더 필터 오류가 영어로 번역되지 않았습니다.");
        Assert(LocalizationManager.Instance.Translate("데이터베이스가 이미 암호화되어 있습니다.") ==
               "The database is already encrypted." &&
               LocalizationManager.Instance.Translate("이전 기록 일부 추정") == "some earlier history estimated" &&
               LocalizationManager.Instance.Translate("기록 삭제에는 항목 선택 또는 검색 조건이 필요합니다.") ==
               "Deleting history requires a selected item or search conditions.",
            "복구·암호화·요약 문구의 영어 번역이 누락되었습니다.");
    }
    finally
    {
        LocalizationManager.Instance.SetLanguage(previousLanguage);
    }
}

static async Task<long> ReadScalarLongAsync(string databasePath, string sql)
{
    await using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    return Convert.ToInt64(await command.ExecuteScalarAsync());
}

static async Task AssertFtsIntegrityAsync(string databasePath, string? password = null)
{
    var builder = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWrite,
        Pooling = false
    };
    if (!string.IsNullOrEmpty(password))
    {
        builder.Password = password;
    }
    await using var connection = new SqliteConnection(builder.ToString());
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText =
        "INSERT INTO recent_items_fts(recent_items_fts, rank) VALUES('integrity-check', 1);";
    await command.ExecuteNonQueryAsync();
}

static async Task<string> ReadHeaderAsync(string path)
{
    await using var stream = File.OpenRead(path);
    var buffer = new byte[16];
    var read = await stream.ReadAsync(buffer);
    return Encoding.ASCII.GetString(buffer, 0, read);
}

static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
{
    using var cancellation = new CancellationTokenSource(timeout);
    while (!await condition())
    {
        try
        {
            await Task.Delay(50, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("실시간 최근 항목 감시 결과를 제한 시간 안에 확인하지 못했습니다.");
        }
    }
}

static JumpListEntry JumpEntry(
    string? target,
    string targetSource = "linkinfo",
    string? uri = null,
    string? env = null,
    DateTimeOffset? lastModified = null,
    DateTimeOffset? linkWrite = null,
    int? accessCount = null,
    string? idListKind = null) =>
    new(
        JumpListSource.Automatic,
        "fixture.automaticDestinations-ms",
        0,
        1,
        null,
        null,
        null,
        lastModified,
        null,
        accessCount,
        target,
        null,
        null,
        null,
        null,
        env,
        null,
        linkWrite,
        targetSource,
        uri,
        null,
        idListKind,
        null,
        null);

static async Task AssertSourceModelAsync(string databasePath, string label)
{
    await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
        $"Data Source={databasePath};Pooling=False");
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = """
        SELECT
            COALESCE((SELECT SUM(open_count) FROM recent_item_sources), 0),
            COALESCE((SELECT SUM(open_count) FROM recent_items), 0),
            (SELECT COUNT(*) FROM recent_items AS r
             WHERE r.open_count <> COALESCE((
                 SELECT SUM(s.open_count) FROM recent_item_sources AS s
                 WHERE s.recent_item_id = r.id), 0)),
            (SELECT COUNT(*) FROM recent_items AS r
             WHERE NOT EXISTS (
                 SELECT 1 FROM recent_item_sources AS s
                 WHERE s.recent_item_id = r.id
                   AND s.collection_source = r.collection_source)),
            (SELECT COUNT(*) FROM recent_items AS r
             WHERE r.confidence <> CASE
                 WHEN EXISTS (
                     SELECT 1 FROM recent_item_sources AS s
                     WHERE s.recent_item_id = r.id AND s.exact_open_count > 0)
                 THEN 'exact' ELSE 'estimated' END),
            (SELECT COUNT(*) FROM recent_item_sources
             WHERE open_count <> exact_open_count + estimated_open_count);
        """;
    await using var reader = await command.ExecuteReaderAsync();
    Assert(await reader.ReadAsync(), label + " 수집원 집계를 읽지 못했습니다.");
    var sourceSum = reader.GetInt64(0);
    var itemSum = reader.GetInt64(1);
    var itemMismatch = reader.GetInt64(2);
    var representativeMismatch = reader.GetInt64(3);
    var confidenceMismatch = reader.GetInt64(4);
    var countMismatch = reader.GetInt64(5);
    Assert(sourceSum == itemSum && itemMismatch == 0 && representativeMismatch == 0 &&
           confidenceMismatch == 0 && countMismatch == 0,
        $"{label} 수집원 집계가 항목 대표값 또는 열기 횟수 합계와 일치하지 않습니다.");
}

static async Task<long[]> ReadSourceCountsAsync(string databasePath, string targetPath)
{
    await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
        $"Data Source={databasePath};Pooling=False");
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = """
        SELECT s.open_count, s.exact_open_count, s.estimated_open_count,
               CASE s.confidence WHEN 'exact' THEN 1 ELSE 0 END
        FROM recent_item_sources AS s
        JOIN recent_items AS r ON r.id = s.recent_item_id
        WHERE r.target_path = $targetPath AND s.collection_source = 'recent'
        LIMIT 1;
        """;
    command.Parameters.AddWithValue("$targetPath", targetPath);
    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync())
    {
        return [];
    }

    return
    [
        reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)
    ];
}

static async Task<(string Source, long OpenCount, long Exact, long Estimated, string Confidence,
    string? AppName, string? AppSource)[]> ReadAllSourceRowsAsync(string databasePath,
    string targetPath)
{
    await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
        $"Data Source={databasePath};Pooling=False");
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = """
        SELECT s.collection_source, s.open_count, s.exact_open_count,
               s.estimated_open_count, s.confidence, s.application_name,
               s.application_source
        FROM recent_item_sources AS s
        JOIN recent_items AS r ON r.id = s.recent_item_id
        WHERE r.target_path = $targetPath
        ORDER BY CASE s.collection_source
                     WHEN 'recent' THEN 3 WHEN 'recentdocs' THEN 2 ELSE 1 END DESC,
                 s.collection_source;
        """;
    command.Parameters.AddWithValue("$targetPath", targetPath);
    var rows = new List<(string, long, long, long, string, string?, string?)>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        rows.Add((
            reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6)));
    }

    return rows.ToArray();
}

static void CreateEditorStateDatabase(string databasePath, string json)
{
    Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
    using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
        $"Data Source={databasePath};Pooling=False");
    connection.Open();
    using (var command = connection.CreateCommand())
    {
        command.CommandText = "CREATE TABLE ItemTable (key TEXT PRIMARY KEY, value TEXT);";
        command.ExecuteNonQuery();
    }

    using (var command = connection.CreateCommand())
    {
        command.CommandText = "INSERT INTO ItemTable (key, value) VALUES ($key, $value);";
        command.Parameters.AddWithValue("$key", "history.recentlyOpenedPathsList");
        command.Parameters.AddWithValue("$value", json);
        command.ExecuteNonQuery();
    }
}

static void SetEditorStateDatabaseValue(string databasePath, string json)
{
    using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
        $"Data Source={databasePath};Pooling=False");
    connection.Open();
    using var command = connection.CreateCommand();
    command.CommandText = "UPDATE ItemTable SET value = $value WHERE key = $key;";
    command.Parameters.AddWithValue("$key", "history.recentlyOpenedPathsList");
    command.Parameters.AddWithValue("$value", json);
    command.ExecuteNonQuery();
}

static string ToEditorFileUri(string path) => new Uri(path).AbsoluteUri;

static string ToVsCodeFileUri(string path)
{
    var segments = path.Split('\\');
    var drive = segments[0].ToLowerInvariant().Replace(":", "%3A", StringComparison.Ordinal);
    return "file:///" + drive + "/" +
           string.Join("/", segments.Skip(1).Select(Uri.EscapeDataString));
}

sealed class FixedHistorySourceCollector(IReadOnlyList<RecentItemCandidate> items) : IHistorySourceCollector
{
    public IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return items;
    }
}

sealed class CountingHistorySourceCollector : IHistorySourceCollector
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _count);
        return [];
    }
}

sealed class FakeRegistryChangeWatcher : IRegistryChangeWatcher
{
    public event EventHandler? Changed;

    public bool IsStarted { get; private set; }
    public bool IsActive { get; private set; }
    public bool IsDisposed { get; private set; }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        IsStarted = true;
        IsActive = true;
    }

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        IsDisposed = true;
        IsActive = false;
    }
}
