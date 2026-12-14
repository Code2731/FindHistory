using System.Globalization;
using System.Text;

namespace FindHistory.Models;

public sealed record SearchQuery(
    IReadOnlyList<string> TextTokens,
    IReadOnlyList<string> Extensions,
    IReadOnlyList<string> Applications,
    IReadOnlyList<CollectionSource> Sources,
    bool? Exists,
    DateOnly? AfterDate = null,
    DateOnly? BeforeDate = null);

public static class SearchQueryParser
{
    public static SearchQuery Parse(string? searchText)
    {
        var textTokens = new List<string>();
        var extensions = new List<string>();
        var applications = new List<string>();
        var sources = new List<CollectionSource>();
        bool? exists = null;
        DateOnly? afterDate = null;
        DateOnly? beforeDate = null;

        foreach (var token in Tokenize(searchText))
        {
            var colon = token.IndexOf(':');
            if (colon <= 0)
            {
                textTokens.Add(token);
                continue;
            }

            var key = token[..colon];
            var value = token[(colon + 1)..].Trim();
            if (value.Length == 0)
            {
                textTokens.Add(token);
                continue;
            }

            if (key.Equals("ext", StringComparison.OrdinalIgnoreCase))
            {
                AddExtensions(extensions, value);
            }
            else if (key.Equals("app", StringComparison.OrdinalIgnoreCase))
            {
                applications.Add(value);
            }
            else if (key.Equals("source", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseSource(value, out var source))
                {
                    sources.Add(source);
                }
                else
                {
                    textTokens.Add(token);
                }
            }
            else if (key.Equals("exists", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBoolean(value, out var parsed))
                {
                    exists = parsed;
                }
                else
                {
                    textTokens.Add(token);
                }
            }
            else if (key.Equals("after", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDate(value, out var parsed))
                {
                    afterDate = afterDate is null || parsed > afterDate ? parsed : afterDate;
                }
                else
                {
                    textTokens.Add(token);
                }
            }
            else if (key.Equals("before", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDate(value, out var parsed))
                {
                    beforeDate = beforeDate is null || parsed < beforeDate ? parsed : beforeDate;
                }
                else
                {
                    textTokens.Add(token);
                }
            }
            else
            {
                // C:\path and https://... contain a colon but are not structured filters.
                textTokens.Add(token);
            }
        }

        return new SearchQuery(
            textTokens,
            Distinct(extensions),
            Distinct(applications),
            sources.Distinct().ToArray(),
            exists,
            afterDate,
            beforeDate);
    }

    private static void AddExtensions(List<string> extensions, string value)
    {
        foreach (var part in value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var extension = part.Trim().TrimStart('*', '.');
            if (extension.Length > 0)
            {
                extensions.Add(extension.ToUpperInvariant());
            }
        }
    }

    private static bool TryParseSource(string value, out CollectionSource source)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "recent":
                source = CollectionSource.Recent;
                return true;
            case "jumplist":
                source = CollectionSource.JumpList;
                return true;
            case "recentdocs":
                source = CollectionSource.RecentDocs;
                return true;
            case "opensave":
                source = CollectionSource.OpenSave;
                return true;
            case "editor":
                source = CollectionSource.Editor;
                return true;
            case "lastvisited":
                source = CollectionSource.LastVisited;
                return true;
            case "uri":
                source = CollectionSource.Uri;
                return true;
            default:
                source = CollectionSource.Recent;
                return false;
        }
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "yes":
                result = true;
                return true;
            case "false":
            case "0":
            case "no":
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }

    private static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value.Trim(),
            ["yyyy-MM-dd", "yyyy.MM.dd", "yyyy/MM/dd", "yyyyMMdd"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    private static string[] Distinct(List<string> values) =>
        values.Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IEnumerable<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var character in text)
        {
            if (character == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(character) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
                continue;
            }

            current.Append(character);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }
}
