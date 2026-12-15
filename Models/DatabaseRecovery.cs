namespace FindHistory.Models;

public sealed record DatabaseIntegrityReport(
    bool QuickCheckPassed,
    string QuickCheckMessage,
    bool SearchIndexPassed,
    string? SearchIndexError,
    bool IsEncrypted,
    bool KeyFilePresent,
    int SchemaVersion);
