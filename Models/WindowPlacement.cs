using System.Windows;

namespace FindHistory.Models;

public sealed record WindowPlacement(
    double Left,
    double Top,
    double Width,
    double Height,
    bool Maximized);

public static class WindowPlacementHelper
{
    public const double MinimumWidth = 320;
    public const double MinimumHeight = 240;

    public static Rect? Normalize(WindowPlacement? placement, Rect virtualScreen)
    {
        if (placement is null ||
            virtualScreen.Width <= 0 || virtualScreen.Height <= 0 ||
            !IsFinite(placement.Left) || !IsFinite(placement.Top) ||
            !IsFinite(placement.Width) || !IsFinite(placement.Height) ||
            placement.Width <= 0 || placement.Height <= 0)
        {
            return null;
        }

        var width = Math.Clamp(placement.Width,
            Math.Min(MinimumWidth, virtualScreen.Width), virtualScreen.Width);
        var height = Math.Clamp(placement.Height,
            Math.Min(MinimumHeight, virtualScreen.Height), virtualScreen.Height);
        var maxLeft = virtualScreen.Left + virtualScreen.Width - width;
        var maxTop = virtualScreen.Top + virtualScreen.Height - height;
        var left = Math.Clamp(placement.Left, virtualScreen.Left, maxLeft);
        var top = Math.Clamp(placement.Top, virtualScreen.Top, maxTop);
        return new Rect(left, top, width, height);
    }

    public static WindowPlacement? Capture(Window window)
    {
        var bounds = window.RestoreBounds;
        if (bounds.IsEmpty ||
            bounds.Width <= 0 || bounds.Height <= 0 ||
            !IsFinite(bounds.Left) || !IsFinite(bounds.Top) ||
            !IsFinite(bounds.Width) || !IsFinite(bounds.Height))
        {
            return null;
        }
        return new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            window.WindowState == WindowState.Maximized);
    }

    public static bool Apply(Window window, WindowPlacement? placement)
    {
        var virtualScreen = GetVirtualScreen();
        var normalized = Normalize(placement, virtualScreen);
        if (normalized is not { } bounds)
        {
            return false;
        }
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.WindowState = WindowState.Normal;
        window.Left = bounds.Left;
        window.Top = bounds.Top;
        window.Width = bounds.Width;
        window.Height = bounds.Height;
        if (placement!.Maximized)
        {
            window.WindowState = WindowState.Maximized;
        }
        return true;
    }

    public static bool ClampToVirtualScreen(Window window)
    {
        if (window.WindowState != WindowState.Normal)
        {
            return false;
        }
        var current = new WindowPlacement(
            window.Left, window.Top, window.Width, window.Height, false);
        var normalized = Normalize(current, GetVirtualScreen());
        if (normalized is not { } bounds)
        {
            return false;
        }
        if (Math.Abs(window.Left - bounds.Left) < 0.5 &&
            Math.Abs(window.Top - bounds.Top) < 0.5 &&
            Math.Abs(window.Width - bounds.Width) < 0.5 &&
            Math.Abs(window.Height - bounds.Height) < 0.5)
        {
            return false;
        }
        window.Left = bounds.Left;
        window.Top = bounds.Top;
        window.Width = bounds.Width;
        window.Height = bounds.Height;
        return true;
    }

    private static Rect GetVirtualScreen() => new(
        SystemParameters.VirtualScreenLeft,
        SystemParameters.VirtualScreenTop,
        SystemParameters.VirtualScreenWidth,
        SystemParameters.VirtualScreenHeight);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
