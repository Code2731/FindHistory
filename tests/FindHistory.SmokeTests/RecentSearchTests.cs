using System.Text.Json;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class RecentSearchTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "recent-searches");
        Directory.CreateDirectory(root);
        var settingsPath = Path.Combine(root, "settings.json");
        var settings = new AppSettingsService(settingsPath);
        Check(settings.RecentSearches.Count == 0, "Recent searches were not empty initially.");
        Check(!settings.AddRecentSearch(null) && !settings.AddRecentSearch("   "),
            "Blank recent searches were accepted.");
        Check(settings.AddRecentSearch("  *.pdf   report  ") &&
              settings.RecentSearches.SequenceEqual(["*.pdf report"]),
            "Recent search whitespace was not normalized.");
        Check(!settings.AddRecentSearch("*.pdf report"),
            "Repeated most-recent search was saved again.");
        Check(settings.AddRecentSearch("*.PDF REPORT") &&
              settings.RecentSearches.SequenceEqual(["*.PDF REPORT"]),
            "Case-insensitive recent search was duplicated.");
        // Add in ascending order so the newest item is unambiguous.
        settings.ClearRecentSearches();
        for (var index = 0; index < 12; index++)
        {
            settings.AddRecentSearch($"query {index:D2}");
        }
        Check(settings.RecentSearches.SequenceEqual(
                Enumerable.Range(2, 10).Reverse().Select(index => $"query {index:D2}")),
            "Recent search limit did not keep the newest entries.");
        Check(!settings.AddRecentSearch(new string('x', AppSettingsService.MaxRecentSearchLength + 1)),
            "Overlong recent search was accepted.");
        var reloaded = new AppSettingsService(settingsPath);
        Check(reloaded.RecentSearches.SequenceEqual(settings.RecentSearches),
            "Recent searches were not persisted across restart.");
        Check(!settings.RemoveRecentSearch(null) && !settings.RemoveRecentSearch("   ") &&
              !settings.RemoveRecentSearch("missing"),
            "Blank or missing recent search removal was accepted.");
        Check(settings.RemoveRecentSearch("  QUERY   05  ") &&
              settings.RecentSearches.Count == 9 &&
              settings.RecentSearches.SequenceEqual(
                  Enumerable.Range(2, 10).Reverse().Where(index => index != 5)
                      .Select(index => $"query {index:D2}")) &&
              new AppSettingsService(settingsPath).RecentSearches.SequenceEqual(settings.RecentSearches),
            "Single recent search removal did not normalize, persist, or preserve other entries.");
        Check(settings.ClearRecentSearches() && settings.RecentSearches.Count == 0 &&
              !settings.ClearRecentSearches() &&
              new AppSettingsService(settingsPath).RecentSearches.Count == 0,
            "Recent search clearing was not persisted.");

        var malformedPath = Path.Combine(root, "normalize.json");
        var malformed = JsonSerializer.Serialize(new
        {
            RecentSearches = new[]
            {
                "  alpha   beta  ", "ALPHA BETA", "", "  ",
                new string('z', AppSettingsService.MaxRecentSearchLength + 1), "gamma"
            }
        });
        await File.WriteAllTextAsync(malformedPath, malformed);
        var normalized = new AppSettingsService(malformedPath);
        Check(normalized.RecentSearches.SequenceEqual(["alpha beta", "gamma"]),
            "Loaded recent searches were not normalized.");

        var dataRoot = Path.Combine(root, "vm-data");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var vmSettings = new AppSettingsService(Path.Combine(dataRoot, "settings.json"));
        vmSettings.SetRecordingPaused(true);
        vmSettings.AddRecentSearch("*.pdf report");
        vmSettings.AddRecentSearch("invoice");
        vmSettings.AddRecentSearch("log");
        await using var database = new RecentDatabase(Path.Combine(dataRoot, "history.db"));
        await database.InitializeAsync();
        var log = new AppLogService(Path.Combine(dataRoot, "logs"));
        await using var monitor = new RecentItemsMonitor(database, new ShortcutResolver(), recent, log, vmSettings);
        using var vm = new MainViewModel(database, monitor, new AutoStartService(), vmSettings, log);
        await vm.InitializeAsync();
        Check(vm.SearchSuggestions.SequenceEqual(["log", "invoice", "*.pdf report"]),
            "Initial recent search suggestions are incorrect.");

        vm.SearchText = "PDF";
        Check(vm.SearchSuggestions.SequenceEqual(["*.pdf report"]),
            "Case-insensitive recent search filtering is incorrect.");
        vm.SearchText = "*.pdf report";
        Check(vm.SearchSuggestions.Count == 0,
            "Exact recent search match was still suggested.");
        vm.SearchText = "   ";
        Check(vm.SearchSuggestions.SequenceEqual(["log", "invoice", "*.pdf report"]),
            "Whitespace search text did not show all recent searches.");
        Check(!vm.CommitCurrentSearch(), "Blank current search was committed.");

        var suggestionNotifications = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SearchSuggestions))
            {
                suggestionNotifications++;
            }
        };
        vm.SearchText = "new   query";
        Check(vm.CommitCurrentSearch() &&
              new AppSettingsService(Path.Combine(dataRoot, "settings.json")).RecentSearches[0] == "new query" &&
              suggestionNotifications > 0,
            "Current search was not committed or notified.");
        vm.SearchText = "new query";
        Check(vm.SearchSuggestions.Count == 0, "Committed current search was still suggested.");
        vm.SearchText = string.Empty;
        Check(vm.SearchSuggestions[0] == "new query" &&
              vm.SearchSuggestions.Count == 4,
            "Committed recent search did not appear first.");

        vm.SearchText = "new query";
        vm.ApplySearchSuggestion("log");
        Check(vm.SearchText == "log" &&
              new AppSettingsService(Path.Combine(dataRoot, "settings.json")).RecentSearches[0] == "log",
            "Applying a recent search suggestion did not update the query or ordering.");
        vm.SearchText = string.Empty;
        Check(vm.SearchSuggestions.SequenceEqual(["log", "new query", "invoice", "*.pdf report"]),
            "Applied suggestion ordering is incorrect.");
        Check(vm.RemoveRecentSearch("  NEW   QUERY ") &&
              vm.SearchSuggestions.SequenceEqual(["log", "invoice", "*.pdf report"]) &&
              vmSettings.RecentSearches.SequenceEqual(["log", "invoice", "*.pdf report"]) &&
              !vm.RemoveRecentSearch("missing"),
            "Screen model single recent search removal failed or changed other suggestions.");

        Check(vm.ClearRecentSearches() && vm.SearchSuggestions.Count == 0 &&
              vmSettings.RecentSearches.Count == 0 && !vm.ClearRecentSearches(),
            "Screen model recent search clearing failed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
