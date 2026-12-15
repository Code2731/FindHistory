using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace FindHistory.Services;

public static class ThemeManager
{
    public const string Dark = "dark";
    public const string Light = "light";

    private static readonly IReadOnlyDictionary<string, string> DarkPalette =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PageBrush"] = "#0C0C10",
            ["SurfaceBrush"] = "#17171C",
            ["SurfaceRaisedBrush"] = "#202027",
            ["SurfaceHoverBrush"] = "#292932",
            ["BorderBrush"] = "#34343D",
            ["TextBrush"] = "#F5F5F7",
            ["SecondaryTextBrush"] = "#B9B9C4",
            ["TertiaryTextBrush"] = "#898995",
            ["AccentBrush"] = "#60CDFF",
            ["AccentHoverBrush"] = "#8ADAFF",
            ["AccentTextBrush"] = "#002A3D",
            ["AccentContainerBrush"] = "#143246",
            ["SuccessBrush"] = "#6CCB8E",
            ["DangerBrush"] = "#E5484D",
            ["DangerTextBrush"] = "#FFB4B4",
            ["DangerSurfaceBrush"] = "#2A1518",
            ["InfoSurfaceBrush"] = "#121F24",
            ["InfoBorderBrush"] = "#254350",
            ["InfoTextBrush"] = "#A9D8E9",
            ["HeatmapLevel0Brush"] = "#24242B",
            ["HeatmapLevel1Brush"] = "#17384A",
            ["HeatmapLevel2Brush"] = "#1E516A",
            ["HeatmapLevel3Brush"] = "#28708F",
            ["WarningBrush"] = "#D9A441",
            ["TableHeaderBrush"] = "#131318",
            ["ScrollBarThumbBrush"] = "#555560"
        };

    private static readonly IReadOnlyDictionary<string, string> LightPalette =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PageBrush"] = "#F4F6FA",
            ["SurfaceBrush"] = "#FFFFFF",
            ["SurfaceRaisedBrush"] = "#F7F9FC",
            ["SurfaceHoverBrush"] = "#E9EEF5",
            ["BorderBrush"] = "#CBD5E1",
            ["TextBrush"] = "#141922",
            ["SecondaryTextBrush"] = "#465163",
            ["TertiaryTextBrush"] = "#667085",
            ["AccentBrush"] = "#0067B8",
            ["AccentHoverBrush"] = "#005A9E",
            ["AccentTextBrush"] = "#FFFFFF",
            ["AccentContainerBrush"] = "#D6E9F8",
            ["SuccessBrush"] = "#107C10",
            ["DangerBrush"] = "#C42B1C",
            ["DangerTextBrush"] = "#9E1F24",
            ["DangerSurfaceBrush"] = "#FDE7E9",
            ["InfoSurfaceBrush"] = "#EAF3F8",
            ["InfoBorderBrush"] = "#B6D6E6",
            ["InfoTextBrush"] = "#0F4C64",
            ["HeatmapLevel0Brush"] = "#E7EBF1",
            ["HeatmapLevel1Brush"] = "#D3E7F7",
            ["HeatmapLevel2Brush"] = "#A9D1EF",
            ["HeatmapLevel3Brush"] = "#73B3E2",
            ["WarningBrush"] = "#9A5B00",
            ["TableHeaderBrush"] = "#EEF2F8",
            ["ScrollBarThumbBrush"] = "#B4BECB"
        };

    public static event EventHandler? ThemeChanged;

    public static string CurrentTheme { get; private set; } = Dark;

    public static bool IsLight =>
        string.Equals(CurrentTheme, Light, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? theme) =>
        string.Equals(theme, Light, StringComparison.OrdinalIgnoreCase) ? Light : Dark;

    public static void Apply(string? theme)
    {
        var normalized = Normalize(theme);
        CurrentTheme = normalized;
        var application = System.Windows.Application.Current;
        if (application is not null)
        {
            var light = normalized == Light;
            var palette = light ? LightPalette : DarkPalette;
            var resources = application.Resources;
            foreach (var pair in palette)
            {
                resources[pair.Key] = CreateBrush(pair.Value);
            }

            var selectionBackground = CreateBrush(light ? "#D6E9F8" : "#143246");
            var selectionForeground = CreateBrush(light ? "#141922" : "#F5F5F7");
            resources[System.Windows.SystemColors.HighlightBrushKey] = selectionBackground;
            resources[System.Windows.SystemColors.HighlightTextBrushKey] = selectionForeground;
            resources[System.Windows.SystemColors.InactiveSelectionHighlightBrushKey] = selectionBackground;
            resources[System.Windows.SystemColors.InactiveSelectionHighlightTextBrushKey] = selectionForeground;
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ApplyWindowChrome(Window window)
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var enabled = IsLight ? 0 : 1;
            var darkModeAttribute = Environment.OSVersion.Version.Build >= 18985 ? 20 : 19;
            DwmSetWindowAttribute(handle, darkModeAttribute, ref enabled, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)!;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr windowHandle, int attribute,
        ref int attributeValue, int attributeSize);
}
