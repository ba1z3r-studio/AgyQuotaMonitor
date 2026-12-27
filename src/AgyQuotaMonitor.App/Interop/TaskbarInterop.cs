using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AgyQuotaMonitor.Core.Layout;

namespace AgyQuotaMonitor.App.Interop;

internal readonly record struct TaskbarEnvironmentSnapshot(
    bool TaskbarAvailable,
    PixelRect TaskbarRect,
    PixelRect TrayNotifyRect,
    PixelRect MonitorRect,
    double DpiScale,
    bool IsFullscreenAppActive);

internal static class TaskbarInterop
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOSENDCHANGING = 0x0400;

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    private const int QUNS_BUSY = 2;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;

    public delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    public static void ApplyToolWindowNoActivateStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var exStyle = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE).ToInt64();
            exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            exStyle &= ~WS_EX_APPWINDOW;
            _ = SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
        }
        catch
        {
            // Ignore style errors on unsupported hosts
        }
    }

    public static IntPtr HookForegroundChanges(WinEventDelegate callback)
    {
        return SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND,
            EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            callback,
            0,
            0,
            WINEVENT_OUTOFCONTEXT);
    }

    public static void UnhookWinEventSafe(IntPtr hookHandle)
    {
        if (hookHandle != IntPtr.Zero)
        {
            _ = UnhookWinEvent(hookHandle);
        }
    }

    public static void PositionTopmostNoActivate(IntPtr hwnd, int leftPx, int topPx, int widthPx, int heightPx)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = SetWindowPos(
            hwnd,
            HWND_TOPMOST,
            leftPx,
            topPx,
            widthPx,
            heightPx,
            SWP_NOACTIVATE | SWP_NOSENDCHANGING);
    }

    public static TaskbarEnvironmentSnapshot CaptureLayout()
    {
        var taskbarHwnd = FindWindow("Shell_TrayWnd", null);
        if (taskbarHwnd == IntPtr.Zero || !IsWindowVisible(taskbarHwnd) || !GetWindowRect(taskbarHwnd, out var tbRect))
        {
            return new TaskbarEnvironmentSnapshot(false, default, default, default, 1.0, false);
        }

        var taskbarPixelRect = ToPixelRect(tbRect);
        if (taskbarPixelRect.IsEmpty)
        {
            return new TaskbarEnvironmentSnapshot(false, default, default, default, 1.0, false);
        }

        var trayHwnd = FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        var trayPixelRect = default(PixelRect);
        if (trayHwnd != IntPtr.Zero && IsWindowVisible(trayHwnd) && GetWindowRect(trayHwnd, out var trRect))
        {
            trayPixelRect = ToPixelRect(trRect);
        }

        var monitorPixelRect = taskbarPixelRect;
        var hMonitor = MonitorFromWindow(taskbarHwnd, MONITOR_DEFAULTTONEAREST);
        if (hMonitor != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMonitor, ref mi))
            {
                monitorPixelRect = ToPixelRect(mi.rcMonitor);
            }
        }

        double dpiScale = 1.0;
        try
        {
            var dpi = GetDpiForWindow(taskbarHwnd);
            if (dpi >= 96)
            {
                dpiScale = dpi / 96.0;
            }
        }
        catch (EntryPointNotFoundException)
        {
            dpiScale = 1.0;
        }

        var isFullscreen = DetectFullscreenApp(monitorPixelRect);

        return new TaskbarEnvironmentSnapshot(
            true,
            taskbarPixelRect,
            trayPixelRect,
            monitorPixelRect,
            dpiScale,
            isFullscreen);
    }

    public static double GetDpiScaleForPoint(int x, int y, double fallbackScale = 1.0)
    {
        try
        {
            var hMonitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
            if (hMonitor != IntPtr.Zero &&
                GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 &&
                dpiX >= 96)
            {
                return dpiX / 96.0;
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Fallback for older OS builds without shcore.dll
        }
        catch (DllNotFoundException)
        {
            // Fallback if shcore.dll unavailable
        }

        return fallbackScale > 0 ? fallbackScale : 1.0;
    }

    private static bool DetectFullscreenApp(PixelRect monitorRect)
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) == 0 &&
                state is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE)
            {
                return true;
            }
        }
        catch
        {
            // Ignore shell notification state errors
        }

        var fgHwnd = GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero || !IsWindowVisible(fgHwnd))
        {
            return false;
        }

        _ = GetWindowThreadProcessId(fgHwnd, out var pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
        {
            return false;
        }

        var className = GetWindowClassName(fgHwnd);
        if (className is "Shell_TrayWnd" or "Progman" or "WorkerW" or "NotifyIconOverflowWindow" or "Windows.UI.Core.CoreWindow")
        {
            return false;
        }

        if (!GetWindowRect(fgHwnd, out var fgRect))
        {
            return false;
        }

        return fgRect.Left <= monitorRect.Left &&
               fgRect.Top <= monitorRect.Top &&
               fgRect.Right >= monitorRect.Right &&
               fgRect.Bottom >= monitorRect.Bottom;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new char[128];
        var len = GetClassName(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : string.Empty;
    }

    private static PixelRect ToPixelRect(RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static IntPtr GetWindowLongPtrCompat(IntPtr hwnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, nIndex) : new IntPtr(GetWindowLong32(hwnd, nIndex));

    private static IntPtr SetWindowLongPtrCompat(IntPtr hwnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hwnd, nIndex, dwNewLong.ToInt32()));
}
