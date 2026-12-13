using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Layout;

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public sealed record TaskbarLayoutInput(
    PixelRect TaskbarRect,
    PixelRect TrayNotifyRect,
    PixelRect MonitorRect,
    int WidgetWidthPx,
    int WidgetHeightPx,
    int GapPx,
    TaskbarWidgetPosition Position,
    bool IsFullscreenAppActive);

public sealed record TaskbarPlacementResult(
    bool ShouldShow,
    int LeftPx,
    int TopPx,
    int WidthPx,
    int HeightPx);

public static class TaskbarWidgetPlacement
{
    public static TaskbarPlacementResult Compute(TaskbarLayoutInput input)
    {
        if (input.IsFullscreenAppActive ||
            input.TaskbarRect.IsEmpty ||
            input.MonitorRect.IsEmpty ||
            input.WidgetWidthPx <= 0 ||
            input.WidgetHeightPx <= 0)
        {
            return new TaskbarPlacementResult(false, 0, 0, 0, 0);
        }

        var tb = input.TaskbarRect;
        var mon = input.MonitorRect;

        // Hide when taskbar is vertical or collapsed/auto-hidden off-screen
        if (tb.Height > tb.Width ||
            tb.Height < 20 ||
            tb.Top >= mon.Bottom - 4 ||
            tb.Bottom <= mon.Top + 4)
        {
            return new TaskbarPlacementResult(false, 0, 0, 0, 0);
        }

        var gap = Math.Max(0, input.GapPx);
        if (tb.Width < input.WidgetWidthPx + (gap * 2))
        {
            return new TaskbarPlacementResult(false, 0, 0, 0, 0);
        }

        var clampedHeight = Math.Min(input.WidgetHeightPx, Math.Max(20, tb.Height - 4));
        var topPx = tb.Top + ((tb.Height - clampedHeight) / 2);

        var minLeft = tb.Left + gap;
        var maxRight = tb.Right - gap;

        var hasValidTray = !input.TrayNotifyRect.IsEmpty &&
                           input.TrayNotifyRect.Left > tb.Left + input.WidgetWidthPx + gap &&
                           input.TrayNotifyRect.Left <= tb.Right;

        int leftPx;
        if (input.Position == TaskbarWidgetPosition.Left)
        {
            var rightLimit = hasValidTray ? Math.Min(maxRight, input.TrayNotifyRect.Left - gap) : maxRight;
            var maxLeft = Math.Max(minLeft, rightLimit - input.WidgetWidthPx);
            leftPx = Math.Clamp(minLeft, minLeft, maxLeft);
        }
        else
        {
            var rightAnchor = hasValidTray ? input.TrayNotifyRect.Left - gap : maxRight;
            var maxLeft = Math.Max(minLeft, rightAnchor - input.WidgetWidthPx);
            leftPx = Math.Clamp(rightAnchor - input.WidgetWidthPx, minLeft, maxLeft);
        }

        return new TaskbarPlacementResult(true, leftPx, topPx, input.WidgetWidthPx, clampedHeight);
    }
}
