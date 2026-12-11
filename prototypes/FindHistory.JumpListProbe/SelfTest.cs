using System.Text;
using FindHistory.JumpList;

namespace FindHistory.JumpListProbe;

internal static class SelfTest
{
    private static int _passed;
    private static int _failed;

    public static int Run()
    {
        _passed = 0;
        _failed = 0;

        Console.WriteLine("FindHistory.JumpListProbe self-test");
        Console.WriteLine();

        TestShellLink();
        TestShellItemIdList();
        TestCompoundFileAndAutomaticV2();
        TestAutomaticV1();
        TestCustomDestinations();
        TestAppId();
        TestApplicationWiring();
        TestRedaction();
        TestRejectsTruncatedAndDamagedData();

        Console.WriteLine();
        Console.WriteLine($"Result: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestShellLink()
    {
        Section("LNK parser");
        byte[] lnk = TestFixtures.BuildLnk();
        Check("parses", ShellLinkParser.TryParse(lnk, out var link, out string? error), error);
        if (link is null)
        {
            return;
        }
        CheckEqual("target", TestFixtures.SampleTargetPath, link.TargetPath);
        CheckEqual("name", "Sample", link.Name);
        CheckEqual("relative", TestFixtures.SampleSuffix, link.RelativePath);
        CheckEqual("arguments", "--test", link.Arguments);
        CheckEqual("file size", TestFixtures.SampleFileSize, link.FileSize);
        CheckEqual("write time", TestFixtures.SampleWriteTime, link.WriteTime);
        CheckEqual("target source", "linkinfo", link.TargetSource);
        CheckEqual("consumed length", lnk.Length, link.ConsumedLength);
    }

    private static void TestShellItemIdList()
    {
        Section("Shell item ID list");
        byte[] idList = TestFixtures.BuildIdList(
            TestFixtures.BuildRootItem(),
            TestFixtures.BuildVolumeItem(),
            TestFixtures.BuildFileEntryItem("Users", "Users"),
            TestFixtures.BuildFileEntryItem("SCREEN~1", "Screenshots"),
            TestFixtures.BuildFileEntryItem("SHOT~1.PNG", "shot.png"));

        var parsed = ShellItemIdListParser.Parse(idList);
        CheckEqual("no parse error", null, parsed.ParseError);
        CheckEqual("file kind", "file", parsed.Kind);
        CheckEqual("file path", TestFixtures.IdListFilePath, parsed.Path);
        CheckEqual("file path is absolute", true, parsed.IsPathAbsolute);
        CheckEqual("item count", 5, parsed.Items.Count);

        byte[] relativeIdList = TestFixtures.BuildIdList(
            TestFixtures.BuildRootItem(new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7")),
            TestFixtures.BuildFileEntryItem("SHOT~1.PNG", "shot.png"));
        var relativeParsed = ShellItemIdListParser.Parse(relativeIdList);
        CheckEqual("known folder path", "shot.png", relativeParsed.Path);
        CheckEqual("known folder path is relative", false, relativeParsed.IsPathAbsolute);

        byte[] relativeLnk = TestFixtures.BuildLnkWithIdListOnly(relativeIdList);
        Check("parses relative IDList LNK",
            ShellLinkParser.TryParse(relativeLnk, out var relativeLink, out string? relativeError), relativeError);
        if (relativeLink is not null)
        {
            CheckEqual("relative target source", "idlist-relative", relativeLink.TargetSource);
            CheckEqual("relative target is not reported as a file", null, relativeLink.TargetPath);
            CheckEqual("relative IDList path is kept", "shot.png", relativeLink.IdListPath);
        }

        byte[] uriIdList = TestFixtures.BuildIdList(
            TestFixtures.BuildRootItem(),
            TestFixtures.BuildUriItem(TestFixtures.IdListUri));
        var uriParsed = ShellItemIdListParser.Parse(uriIdList);
        CheckEqual("URI kind", "uri", uriParsed.Kind);
        CheckEqual("URI value", TestFixtures.IdListUri, uriParsed.Uri);
        CheckEqual("URI has no file path", null, uriParsed.Path);

        byte[] idListLnk = TestFixtures.BuildLnkWithIdListOnly(idList);
        Check("parses IDList-only LNK",
            ShellLinkParser.TryParse(idListLnk, out var link, out string? error), error);
        if (link is not null)
        {
            CheckEqual("target from IDList", TestFixtures.IdListFilePath, link.TargetPath);
            CheckEqual("target source from IDList", "idlist", link.TargetSource);
            CheckEqual("IDList kind", "file", link.IdListKind);
        }

        byte[] uriLnk = TestFixtures.BuildLnkWithIdListOnly(uriIdList);
        Check("parses URI-only LNK",
            ShellLinkParser.TryParse(uriLnk, out var uriLink, out string? uriError), uriError);
        if (uriLink is not null)
        {
            CheckEqual("URI target source", "idlist-uri", uriLink.TargetSource);
            CheckEqual("URI is not a file path", null, uriLink.TargetPath);
            CheckEqual("URI from LNK", TestFixtures.IdListUri, uriLink.IdListUri);
        }
    }

    private static void TestCompoundFileAndAutomaticV2()
    {
        Section("CFB + automatic destinations v6");
        byte[] destList = TestFixtures.BuildDestListV2();
        byte[] lnk = TestFixtures.BuildLnk();
        byte[] cfb = TestFixtures.BuildAutomaticFile(destList, lnk);

        CompoundFile compound;
        try
        {
            compound = CompoundFile.Open(cfb);
            Check("opens compound file", true);
        }
        catch (Exception ex)
        {
            Check("opens compound file", false, ex.Message);
            return;
        }

        Check("stream list contains DestList", compound.StreamNames.Contains("DestList"));
        Check("stream list contains numbered LNK", compound.StreamNames.Contains(TestFixtures.DestListStreamName));
        CheckSequence("DestList bytes", destList, compound.ReadStream("DestList"));
        CheckSequence("numbered stream bytes", lnk, compound.ReadStream(TestFixtures.DestListStreamName));

        var result = AutomaticJumpListReader.Read(cfb, "fixture.automaticDestinations-ms");
        Check("no parse errors", result.Errors.Count == 0, string.Join("; ", result.Errors));
        CheckEqual("entry count", 1, result.EntryCount);
        CheckEqual("DestList entry count", 1, result.DestListEntryCount);
        CheckEqual("link stream count", 1, result.LinkStreamCount);
        CheckEqual("unreferenced streams", 0, result.UnreferencedLinkStreams);
        if (result.Entries.Count == 1)
        {
            var entry = result.Entries[0];
            CheckEqual("DestList entry number", TestFixtures.DestListEntryNumber, entry.EntryNumber);
            CheckEqual("hostname", TestFixtures.SampleHostname, entry.Hostname);
            CheckEqual("target path", TestFixtures.SampleTargetPath, entry.TargetPath);
            CheckEqual("pin status", -1, entry.PinStatus);
            CheckEqual("score", 1.5f, entry.Score);
            CheckEqual("access count", 3, entry.AccessCount);
            CheckEqual("recent rank", 0, entry.RecentRank);
            CheckEqual("last modified", TestFixtures.SampleWriteTime, entry.LastModified);
        }

        byte[] withOrphan = TestFixtures.BuildCompoundFile(
        [
            ("DestList", destList),
            (TestFixtures.DestListStreamName, lnk),
            ("7", lnk)
        ]);
        var orphanResult = AutomaticJumpListReader.Read(withOrphan, "orphan.automaticDestinations-ms");
        CheckEqual("orphan link stream count", 2, orphanResult.LinkStreamCount);
        CheckEqual("orphan entry count", 2, orphanResult.EntryCount);
        CheckEqual("unreferenced streams", 1, orphanResult.UnreferencedLinkStreams);
    }

    private static void TestAutomaticV1()
    {
        Section("Automatic destinations v1");
        byte[] destList = TestFixtures.BuildDestListV1();
        byte[] lnk = TestFixtures.BuildLnk();
        byte[] cfb = TestFixtures.BuildAutomaticFile(destList, lnk);
        var result = AutomaticJumpListReader.Read(cfb, "v1.automaticDestinations-ms");
        Check("no parse errors", result.Errors.Count == 0, string.Join("; ", result.Errors));
        CheckEqual("entry count", 1, result.EntryCount);
        if (result.Entries.Count == 1)
        {
            CheckEqual("target path", TestFixtures.SampleTargetPath, result.Entries[0].TargetPath);
            CheckEqual("entry number", TestFixtures.DestListEntryNumber, result.Entries[0].EntryNumber);
        }
    }

    private static void TestCustomDestinations()
    {
        Section("Custom destinations");
        byte[] lnk = TestFixtures.BuildLnk();
        byte[] custom = TestFixtures.BuildCustomFile(
        [
            new CustomCategory(1, null, 2, []),
            new CustomCategory(0, "Custom", null, [lnk]),
            new CustomCategory(2, null, null, [lnk])
        ]);

        var result = CustomJumpListReader.Read(custom, "fixture.customDestinations-ms");
        Check("no parse errors", result.Errors.Count == 0, string.Join("; ", result.Errors));
        CheckEqual("entry count", 2, result.EntryCount);
        if (result.Entries.Count == 2)
        {
            CheckEqual("custom category name", "Custom", result.Entries[0].CategoryName);
            CheckEqual("custom category type", 0, result.Entries[0].CategoryType);
            CheckEqual("custom target", TestFixtures.SampleTargetPath, result.Entries[0].TargetPath);
            CheckEqual("user task category type", 2, result.Entries[1].CategoryType);
            CheckEqual("user task target", TestFixtures.SampleTargetPath, result.Entries[1].TargetPath);
        }
    }

    private static void TestAppId()
    {
        Section("AppID and application identity");
        CheckEqual("CRC of System notepad",
            "9b9cdc69c1c24e2b",
            AppIdHash.Compute("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\notepad.exe"));
        CheckEqual("CRC of SystemX86 notepad",
            "918e0ecb43d17e23",
            AppIdHash.Compute("{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}\\notepad.exe"));
        CheckEqual("CRC of AUMID",
            "ff99ba2fb2e34b73",
            AppIdHash.Compute("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));

        CheckEqual("normalizes short AppID", "0000000000000abc", AppIdHash.NormalizeOrNull(" 0xABC "));
        CheckEqual("rejects non-hex AppID", null, AppIdHash.NormalizeOrNull("not-an-appid"));
        CheckEqual("rejects overlong AppID", null, AppIdHash.NormalizeOrNull("1234567890abcdef0"));

        CheckEqual("file AppID from name", "9b9cdc69c1c24e2b",
            new JumpListFileResult(
                "9b9cdc69c1c24e2b.automaticDestinations-ms",
                JumpListSource.Automatic,
                [],
                []).AppId);

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows))
        {
            string[] systemCandidates = AppIdPathNormalizer
                .EnumerateCandidates(Path.Combine(windows, "System32", "notepad.exe"))
                .ToArray();
            Check("System32 yields System and SystemX86 candidates",
                systemCandidates.Contains(
                    "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\notepad.exe")
                && systemCandidates.Contains(
                    "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}\\notepad.exe"));
        }

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            string[] programFilesCandidates = AppIdPathNormalizer
                .EnumerateCandidates(Path.Combine(programFiles, "Example", "app.exe"))
                .ToArray();
            Check("Program Files yields KNOWNFOLDERID candidates",
                programFilesCandidates.Contains(
                    "{905E63B6-C1BF-494E-B29C-65B732D3D21A}\\Example\\app.exe"));
        }

        Check("catalog is populated", AppIdCatalog.Count >= 700, $"count={AppIdCatalog.Count}");
        Check("catalog resolves notepad",
            AppIdCatalog.TryGetName("9b9cdc69c1c24e2b", out string? notepadName)
            && notepadName is not null
            && notepadName.Contains("Notepad", StringComparison.OrdinalIgnoreCase));

        var catalogResolver = new AppIdResolver(null);
        AppIdResolution catalogResolution = catalogResolver.Resolve("9b9cdc69c1c24e2b");
        CheckEqual("catalog resolution source", "catalog", catalogResolution.Source);
        Check("catalog resolution has a name", catalogResolution.Name is not null);
        CheckEqual("unknown AppID stays unresolved", null,
            catalogResolver.Resolve("ffffffffffffffff").Name);

        var localIndex = new LocalAppIdIndex();
        const string fakeAumid = "Contoso.FakeApp_0000000000000!App";
        string fakeAumidHash = AppIdHash.Compute(fakeAumid);
        Check("fake AUMID is not in catalog", !AppIdCatalog.TryGetName(fakeAumidHash, out _));
        localIndex.AddAumid(fakeAumid, "Contoso Test");
        var localResolver = new AppIdResolver(localIndex);
        CheckEqual("local AUMID resolution", "Contoso Test",
            localResolver.Resolve(fakeAumidHash).Name);
        CheckEqual("local AUMID source", "aumid",
            localResolver.Resolve(fakeAumidHash).Source);
    }

    private static void TestApplicationWiring()
    {
        Section("Application identity wiring");
        string root = Path.Combine(Path.GetTempPath(), "fh-jumplist-" + Guid.NewGuid().ToString("N"));
        string automatic = Path.Combine(root, "AutomaticDestinations");
        Directory.CreateDirectory(automatic);
        try
        {
            byte[] cfb = TestFixtures.BuildAutomaticFile(
                TestFixtures.BuildDestListV2(),
                TestFixtures.BuildLnk());
            File.WriteAllBytes(
                Path.Combine(automatic, "9b9cdc69c1c24e2b.automaticDestinations-ms"),
                cfb);

            var scan = JumpListScanner.Scan(root, 0, new AppIdResolver(null));
            CheckEqual("scan finds fixture", 1, scan.Files.Count);
            if (scan.Files.Count == 1)
            {
                CheckEqual("scan exposes AppID", "9b9cdc69c1c24e2b", scan.Files[0].AppId);
                Check("scan resolves application", scan.Files[0].ApplicationName is not null);
                CheckEqual("scan records catalog source", "catalog", scan.Files[0].ApplicationSource);
            }

            var plain = JumpListScanner.Scan(root, 0, null);
            CheckEqual("scan without resolver leaves application null", null,
                plain.Files.Count == 1 ? plain.Files[0].ApplicationName : "missing");
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void TestRedaction()
    {
        Section("Redaction");
        string redacted = OutputSanitizer.Path(TestFixtures.SampleTargetPath, showPaths: false);
        Check("redacted path hides directory", !redacted.Contains("Temp", StringComparison.Ordinal));
        Check("redacted path hides filename", !redacted.Contains("sample", StringComparison.OrdinalIgnoreCase));
        Check("redacted path keeps extension", redacted.Contains(".txt", StringComparison.Ordinal));
        CheckEqual("show-paths reveals", TestFixtures.SampleTargetPath,
            OutputSanitizer.Path(TestFixtures.SampleTargetPath, showPaths: true));

        string redactedUri = OutputSanitizer.Uri(TestFixtures.IdListUri, showPaths: false);
        Check("redacted URI keeps scheme", redactedUri.Contains("ms-test", StringComparison.Ordinal));
        Check("redacted URI hides value", !redactedUri.Contains("fixture", StringComparison.Ordinal));
        CheckEqual("show-paths URI reveals", TestFixtures.IdListUri,
            OutputSanitizer.Uri(TestFixtures.IdListUri, showPaths: true));
    }

    private static void TestRejectsTruncatedAndDamagedData()
    {
        Section("Truncated and damaged data");
        byte[] lnk = TestFixtures.BuildLnk();
        Check("rejects truncated LNK", !ShellLinkParser.TryParse(lnk.AsSpan(0, 10), out _, out _));

        byte[] cfb = TestFixtures.BuildAutomaticFile(TestFixtures.BuildDestListV2(), lnk);
        bool threw = false;
        try
        {
            CompoundFile.Open(cfb.AsSpan(0, 100).ToArray());
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        Check("rejects truncated CFB", threw);

        var errors = new List<string>();
        var entries = AutomaticJumpListReader.ParseDestList(TestFixtures.BuildDestListV2().AsSpan(0, 40).ToArray(), errors);
        Check("rejects truncated DestList", entries.Count == 0 && errors.Count > 0, string.Join("; ", errors));

        byte[] custom = TestFixtures.BuildCustomFile(
        [
            new CustomCategory(0, "Custom", null, [lnk])
        ]);
        custom[^1] ^= 0xFF;
        var damaged = CustomJumpListReader.Read(custom, "damaged.customDestinations-ms");
        Check("reports bad custom footer", damaged.Errors.Count > 0, string.Join("; ", damaged.Errors));
    }

    private static void Section(string name)
    {
        Console.WriteLine($"[{name}]");
    }

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"  PASS {name}");
        }
        else
        {
            _failed++;
            Console.WriteLine($"  FAIL {name}{(string.IsNullOrWhiteSpace(detail) ? string.Empty : ": " + detail)}");
        }
    }

    private static void CheckEqual<T>(string name, T expected, T actual)
    {
        bool equal = EqualityComparer<T>.Default.Equals(expected, actual);
        Check(name, equal, $"expected <{expected}>, actual <{actual}>");
    }

    private static void CheckSequence(string name, byte[] expected, byte[] actual)
    {
        Check(name, expected.AsSpan().SequenceEqual(actual), $"expected {expected.Length} bytes, actual {actual.Length}");
    }
}