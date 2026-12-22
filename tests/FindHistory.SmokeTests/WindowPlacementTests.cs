using System.Windows;
using FindHistory.Models;
using FindHistory.Services;

internal static class WindowPlacementTests
{
    public static Task RunAsync(string testRoot)
    {
        var screen = new Rect(0, 0, 1920, 1080);
        var normal = WindowPlacementHelper.Normalize(
            new WindowPlacement(100, 80, 1160, 760, false), screen);
        Check(normal == new Rect(100, 80, 1160, 760),
            "Valid window placement was not preserved.");

        var offscreen = WindowPlacementHelper.Normalize(
            new WindowPlacement(5000, 3000, 800, 600, false), screen);
        Check(offscreen == new Rect(1120, 480, 800, 600),
            "Off-screen placement was not clamped into the virtual screen.");

        var multiMonitor = WindowPlacementHelper.Normalize(
            new WindowPlacement(-1500, 50, 800, 600, false),
            new Rect(-1920, 0, 3840, 1080));
        Check(multiMonitor == new Rect(-1500, 50, 800, 600),
            "Negative left coordinate on a secondary monitor was not preserved.");

        var oversized = WindowPlacementHelper.Normalize(
            new WindowPlacement(0, 0, 5000, 4000, false), screen);
        Check(oversized == new Rect(0, 0, 1920, 1080),
            "Oversized window was not constrained to the virtual screen.");
        var tiny = WindowPlacementHelper.Normalize(
            new WindowPlacement(0, 0, 10, 10, false), screen);
        Check(tiny == new Rect(0, 0, WindowPlacementHelper.MinimumWidth,
                WindowPlacementHelper.MinimumHeight),
            "Tiny window size was not clamped to the minimum.");

        foreach (var invalid in new[]
                 {
                     new WindowPlacement(double.NaN, 0, 800, 600, false),
                     new WindowPlacement(0, double.PositiveInfinity, 800, 600, false),
                     new WindowPlacement(0, 0, 0, 600, false),
                     new WindowPlacement(0, 0, 800, -1, false)
                 })
        {
            Check(WindowPlacementHelper.Normalize(invalid, screen) is null,
                "Invalid window placement was accepted.");
        }
        Check(WindowPlacementHelper.Normalize(new WindowPlacement(0, 0, 800, 600, false),
                new Rect(0, 0, 0, 600)) is null,
            "Non-positive virtual screen was accepted.");

        var settingsPath = Path.Combine(testRoot, "window-placement-settings.json");
        Directory.CreateDirectory(testRoot);
        var settings = new AppSettingsService(settingsPath);
        Check(settings.GetWindowPlacement() is null, "Default window placement was not empty.");
        var saved = new WindowPlacement(12.5, -8, 1300, 900, true);
        settings.SetWindowPlacement(saved);
        Check(new AppSettingsService(settingsPath).GetWindowPlacement() == saved,
            "Window placement was not persisted.");
        settings.SetWindowPlacement(new WindowPlacement(double.NaN, 0, 100, 100, false));
        Check(settings.GetWindowPlacement() == saved,
            "Invalid window placement changed the stored placement.");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
