using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FindHistory.JumpList;

namespace FindHistory.JumpListProbe;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }

        string defaultRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Recent");
        string root = defaultRoot;
        int limit = 20;
        bool json = false;
        bool showPaths = false;
        bool selfTest = false;
        bool localApps = false;
        bool benchmark = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--self-test":
                    selfTest = true;
                    break;
                case "--root":
                    if (++i >= args.Length)
                    {
                        return UsageError("--root requires a directory path.");
                    }
                    root = args[i];
                    break;
                case "--limit":
                    if (++i >= args.Length || !int.TryParse(args[i], out limit) || limit < 0)
                    {
                        return UsageError("--limit requires a non-negative integer.");
                    }
                    break;
                case "--json":
                    json = true;
                    break;
                case "--show-paths":
                    showPaths = true;
                    break;
                case "--local-apps":
                    localApps = true;
                    break;
                case "--benchmark":
                    benchmark = true;
                    break;
                case "--help":
                case "-h":
                    PrintUsage();
                    return 0;
                default:
                    return UsageError($"Unknown argument: {args[i]}");
            }
        }

        if (selfTest)
        {
            return SelfTest.Run();
        }

        if (benchmark)
        {
            return RunBenchmark(root);
        }

        JumpListScanResult result;
        LocalAppIdIndex? localIndex = null;
        try
        {
            if (localApps)
            {
                localIndex = LocalAppIdIndex.Build();
            }
            result = JumpListScanner.Scan(root, limit, new AppIdResolver(localIndex));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Scan failed: {ex.Message}");
            return 2;
        }

        if (json)
        {
            WriteJson(root, result, showPaths, localIndex?.Count ?? 0);
        }
        else
        {
            WriteText(root, result, showPaths, localIndex?.Count ?? 0);
        }

        return 0;
    }

    private static void WriteText(string root, JumpListScanResult result, bool showPaths, int localIndexCount)
    {
        int automaticFiles = result.Files.Count(f => f.Source == JumpListSource.Automatic);
        int customFiles = result.Files.Count - automaticFiles;
        int identifiedFiles = result.Files.Count(f => f.ApplicationName is not null);
        Console.WriteLine("FindHistory Jump List Probe (read-only)");
        Console.WriteLine($"Root: {(showPaths ? root : "<redacted>")}");
        Console.WriteLine(
            $"Files: {result.Files.Count} (automatic {automaticFiles}, custom {customFiles})  " +
            $"Entries: {result.EntryCount}  Errors: {result.ErrorCount}");
        Console.WriteLine(
            $"Applications: {identifiedFiles}/{result.Files.Count} files identified  " +
            $"catalog={AppIdCatalog.Count}" +
            (localIndexCount > 0 ? $"  local={localIndexCount}" : string.Empty));
        Console.WriteLine();

        foreach (var file in result.Files)
        {
            string mapping = file.Source == JumpListSource.Automatic
                ? $"  destList={file.DestListEntryCount?.ToString() ?? "-"}" +
                  $" streams={file.LinkStreamCount?.ToString() ?? "-"}" +
                  $" unref={file.UnreferencedLinkStreams?.ToString() ?? "-"}"
                : string.Empty;
            Console.WriteLine(
                $"[{file.Source.ToString().ToLowerInvariant()}] {file.FileName}  " +
                $"entries={file.EntryCount} errors={file.Errors.Count}{mapping}");
            if (file.AppId is not null)
            {
                string application = file.ApplicationName ?? "<unknown>";
                string source = file.ApplicationSource is not null ? $" source={file.ApplicationSource}" : string.Empty;
                Console.WriteLine($"  app={application}{source} appId={file.AppId}");
                if (showPaths && file.ApplicationDetail is not null)
                {
                    Console.WriteLine($"  appDetail={file.ApplicationDetail}");
                }
            }
            foreach (string error in file.Errors)
            {
                Console.WriteLine($"  ! {error}");
            }

            foreach (var entry in file.Entries)
            {
                string location = entry.Source == JumpListSource.Automatic
                    ? $"#{entry.DestListIndex?.ToString() ?? "-"} number={FormatEntryNumber(entry.EntryNumber)}"
                    : $"category={entry.CategoryName ?? "<none>"} type={entry.CategoryType?.ToString() ?? "-"}";

                var metadata = new List<string>();
                if (entry.LastModified is not null)
                {
                    metadata.Add($"last={entry.LastModified:yyyy-MM-dd HH:mm:ss zzz}");
                }
                if (entry.PinStatus is not null)
                {
                    metadata.Add($"pin={entry.PinStatus}");
                }
                if (entry.AccessCount is not null)
                {
                    metadata.Add($"access={entry.AccessCount}");
                }
                if (entry.RecentRank is not null)
                {
                    metadata.Add($"rank={entry.RecentRank}");
                }
                if (entry.Score is not null)
                {
                    metadata.Add($"score={entry.Score:0.###}");
                }
                if (entry.Hostname is not null)
                {
                    metadata.Add($"host={OutputSanitizer.Text(entry.Hostname, showPaths, 32)}");
                }
                if (entry.LinkWriteTime is not null)
                {
                    metadata.Add($"linkWrite={entry.LinkWriteTime:yyyy-MM-dd HH:mm:ss zzz}");
                }

                Console.WriteLine($"  {location}  {string.Join("  ", metadata)}");
                Console.WriteLine($"    target={OutputSanitizer.Path(entry.TargetPath, showPaths)}");
                if (entry.TargetSource is not null)
                {
                    Console.WriteLine($"    targetSource={entry.TargetSource}");
                }
                if (entry.UriTarget is not null)
                {
                    Console.WriteLine($"    uri={OutputSanitizer.Uri(entry.UriTarget, showPaths)}");
                }
                if (entry.IdListPath is not null && entry.TargetSource != "idlist")
                {
                    Console.WriteLine($"    idlistTarget={OutputSanitizer.Path(entry.IdListPath, showPaths)}");
                }
                if (entry.IdListKind is not null)
                {
                    Console.WriteLine($"    idlistKind={entry.IdListKind}");
                }
                if (entry.IdListError is not null)
                {
                    Console.WriteLine($"    idlistError={entry.IdListError}");
                }
                if (entry.Name is not null)
                {
                    Console.WriteLine($"    name={OutputSanitizer.Text(entry.Name, showPaths)}");
                }
                if (entry.RelativePath is not null)
                {
                    Console.WriteLine($"    relative={OutputSanitizer.Path(entry.RelativePath, showPaths)}");
                }
                if (entry.Arguments is not null)
                {
                    Console.WriteLine($"    arguments={OutputSanitizer.Text(entry.Arguments, showPaths)}");
                }
                if (entry.EnvironmentTarget is not null)
                {
                    Console.WriteLine($"    environment={OutputSanitizer.Path(entry.EnvironmentTarget, showPaths)}");
                }
                if (entry.FileSize is not null)
                {
                    Console.WriteLine($"    fileSize={entry.FileSize}");
                }
                if (entry.ParseError is not null)
                {
                    Console.WriteLine($"    error={entry.ParseError}");
                }
            }
            Console.WriteLine();
        }
    }

    private static void WriteJson(string root, JumpListScanResult result, bool showPaths, int localIndexCount)
    {
        var report = new
        {
            generatedAt = DateTimeOffset.Now,
            root = showPaths ? root : "<redacted>",
            showPaths,
            applicationCatalogCount = AppIdCatalog.Count,
            localApplicationCount = localIndexCount,
            files = result.Files.Select(file => new
            {
                name = file.FileName,
                source = file.Source.ToString().ToLowerInvariant(),
                appId = file.AppId,
                application = file.ApplicationName,
                applicationSource = file.ApplicationSource,
                applicationDetail = showPaths ? file.ApplicationDetail : null,
                entries = file.EntryCount,
                destListEntries = file.DestListEntryCount,
                linkStreams = file.LinkStreamCount,
                unreferencedLinkStreams = file.UnreferencedLinkStreams,
                errors = file.Errors,
                items = file.Entries.Select(entry => new
                {
                    destListIndex = entry.DestListIndex,
                    entryNumber = entry.EntryNumber is int number ? number.ToString("x") : null,
                    category = entry.CategoryName,
                    categoryType = entry.CategoryType,
                    hostname = OutputSanitizer.Text(entry.Hostname, showPaths, 32),
                    lastModified = entry.LastModified,
                    pinned = entry.PinStatus,
                    accessCount = entry.AccessCount,
                    recentRank = entry.RecentRank,
                    score = entry.Score,
                    target = OutputSanitizer.Path(entry.TargetPath, showPaths),
                    targetSource = entry.TargetSource,
                    uriTarget = OutputSanitizer.Uri(entry.UriTarget, showPaths),
                    idListPath = OutputSanitizer.Path(entry.IdListPath, showPaths),
                    idListKind = entry.IdListKind,
                    idListError = entry.IdListError,
                    name = OutputSanitizer.Text(entry.Name, showPaths),
                    relativePath = OutputSanitizer.Path(entry.RelativePath, showPaths),
                    workingDirectory = OutputSanitizer.Path(entry.WorkingDirectory, showPaths),
                    arguments = OutputSanitizer.Text(entry.Arguments, showPaths),
                    environmentTarget = OutputSanitizer.Path(entry.EnvironmentTarget, showPaths),
                    fileSize = entry.FileSize,
                    linkWriteTime = entry.LinkWriteTime,
                    error = entry.ParseError
                })
            })
        };

        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string FormatEntryNumber(int? value)
    {
        return value is int number ? number.ToString("x") : "-";
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine(message);
        PrintUsage();
        return 2;
    }

    private static int RunBenchmark(string root)
    {
        try
        {
            var resolver = new AppIdResolver(null);
            var warmup = JumpListScanner.Scan(root, 0, resolver);
            var timings = new List<double>();
            JumpListScanResult result = warmup;
            for (var index = 0; index < 5; index++)
            {
                var stopwatch = Stopwatch.StartNew();
                result = JumpListScanner.Scan(root, 0, resolver);
                stopwatch.Stop();
                timings.Add(stopwatch.Elapsed.TotalMilliseconds);
            }

            timings.Sort();
            var median = timings[timings.Count / 2];
            var mean = timings.Average();
            Console.WriteLine("FindHistory Jump List parse benchmark (read-only, in-process)");
            Console.WriteLine(
                $"Files: {result.Files.Count}  Entries: {result.EntryCount}  Errors: {result.ErrorCount}");
            Console.WriteLine(
                $"Scans: {timings.Count} + 1 warmup  " +
                $"min={timings[0]:F1} ms  median={median:F1} ms  " +
                $"mean={mean:F1} ms  max={timings[^1]:F1} ms");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Benchmark failed: {ex.Message}");
            return 2;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            FindHistory.JumpListProbe - read-only Jump List inspector

            Usage:
              dotnet run --project prototypes/FindHistory.JumpListProbe -- [options]

            Options:
              --root <dir>    Recent directory, AutomaticDestinations, or CustomDestinations.
                              Defaults to %APPDATA%\Microsoft\Windows\Recent.
              --limit <n>     Maximum files per directory, largest first. 0 means no limit. Default: 20.
              --json          Emit JSON instead of text.
              --show-paths    Reveal paths, URIs, and hostnames. Redacted by default.
              --local-apps    Also resolve AppIDs from installed packages, Start Menu
                              shortcuts, and Explorer usage. Stays on this machine.
              --benchmark     Parse all files five times in-process and print timings.
              --self-test     Run synthetic fixture tests and exit.
              --help          Show this help.
            """);
    }
}

public static class OutputSanitizer
{
    public static string Path(string? value, bool showPaths)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "<none>";
        }
        if (showPaths)
        {
            return Truncate(value, 200);
        }

        string extension = string.Empty;
        try
        {
            extension = System.IO.Path.GetExtension(value);
        }
        catch (ArgumentException)
        {
        }
        string suffix = extension.Length > 0 ? $", ext={extension}" : string.Empty;
        return $"<redacted:{value.Length} chars{suffix}>";
    }

    public static string Uri(string? value, bool showPaths, int maxLength = 160)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "<none>";
        }
        if (showPaths)
        {
            return Truncate(value, maxLength);
        }
        int colon = value.IndexOf(':');
        string scheme = colon > 0 ? value[..colon] : "unknown";
        return $"<redacted-uri:{scheme}, {value.Length} chars>";
    }

    public static string Text(string? value, bool showPaths, int maxLength = 80)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "<none>";
        }
        return showPaths ? Truncate(value, maxLength) : $"<redacted:{value.Length} chars>";
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength] + "...";
    }
}