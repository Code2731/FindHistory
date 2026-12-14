namespace FindHistory.Services;

/// <summary>
/// Normalizes HTTP(S) addresses without contacting the network. Application
/// protocols such as ms-gamingoverlay: are deliberately not web history.
/// </summary>
public static class WebUriRules
{
    public const int MaximumLength = 4096;
    public const int MaximumDisplayLength = 120;

    public static bool IsWebAddress(string? value) =>
        TryNormalize(value, out _, out _);

    public static bool TryNormalize(string? value, out Uri uri, out string normalized)
    {
        uri = null!;
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaximumLength ||
            !Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host) || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        uri = parsed;
        normalized = parsed.AbsoluteUri;
        return true;
    }

    public static string GetDisplayName(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var path = uri.AbsolutePath;
        string display;
        if (path.Length <= 1)
        {
            display = uri.Authority;
        }
        else
        {
            string decodedPath;
            try
            {
                decodedPath = Uri.UnescapeDataString(path);
            }
            catch (UriFormatException)
            {
                decodedPath = path;
            }
            display = uri.Authority + decodedPath.TrimEnd('/');
        }

        return display.Length <= MaximumDisplayLength
            ? display
            : display[..(MaximumDisplayLength - 1)] + "…";
    }
}
