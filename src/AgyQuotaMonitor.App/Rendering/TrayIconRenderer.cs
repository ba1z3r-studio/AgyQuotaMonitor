using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.App.Rendering;

internal static class TrayIconRenderer
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateQuotaIcon(
        QuotaSnapshot? snapshot,
        bool isLoading,
        bool hasError,
        UsageDisplayMode displayMode = UsageDisplayMode.Remaining,
        TrayIconStyle style = TrayIconStyle.Badge,
        QuotaErrorKind errorKind = QuotaErrorKind.None)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        var isWarningError = errorKind is QuotaErrorKind.Offline or QuotaErrorKind.RateLimited or QuotaErrorKind.Timeout;
        var lowestBucket = snapshot?.GetLowestFiveHourBucket();
        Color accentColor;
        string label;
        double fillFraction = 0.0;

        if (lowestBucket is not null)
        {
            accentColor = lowestBucket.HealthStatus switch
            {
                QuotaHealthStatus.Critical => Color.FromArgb(252, 129, 129),
                QuotaHealthStatus.Low => Color.FromArgb(246, 173, 85),
                _ => Color.FromArgb(79, 209, 197)
            };

            if (displayMode == UsageDisplayMode.Used)
            {
                label = lowestBucket.UsedPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
                fillFraction = lowestBucket.UsedFraction;
            }
            else
            {
                label = lowestBucket.RemainingPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
                fillFraction = lowestBucket.RemainingFraction;
            }
        }
        else if (hasError)
        {
            accentColor = isWarningError
                ? Color.FromArgb(246, 173, 85)
                : Color.FromArgb(252, 129, 129);
            label = errorKind == QuotaErrorKind.Offline ? "OFF" : "!";
        }
        else
        {
            accentColor = Color.FromArgb(148, 163, 184);
            label = isLoading ? ".." : "--";
        }

        using var bgBrush = new SolidBrush(Color.FromArgb(24, 27, 34));
        using var path = CreateRoundedRect(new RectangleF(1.5f, 1.5f, size - 3f, size - 3f), 6.5f);
        g.FillPath(bgBrush, path);

        if (style == TrayIconStyle.Gauge)
        {
            using var subtleBorder = new Pen(Color.FromArgb(50, 56, 70), 1.5f);
            g.DrawPath(subtleBorder, path);

            var arcRect = new RectangleF(4.5f, 4.5f, size - 9f, size - 9f);
            using var trackPen = new Pen(Color.FromArgb(44, 50, 62), 3.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawArc(trackPen, arcRect, 150f, 240f);

            var sweep = (float)(240.0 * Math.Clamp(fillFraction, 0.0, 1.0));
            if (sweep > 1.5f)
            {
                using var fillPen = new Pen(accentColor, 3.2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawArc(fillPen, arcRect, 150f, sweep);
            }

            var gaugeFontSize = label.Length >= 3 ? 9.0f : 11.0f;
            DrawCenteredLabel(g, label, gaugeFontSize, new RectangleF(0, 1.5f, size, size));
        }
        else
        {
            using var borderPen = new Pen(accentColor, 2.5f);
            g.DrawPath(borderPen, path);

            var badgeFontSize = label.Length >= 3 ? 10.5f : 13.0f;
            DrawCenteredLabel(g, label, badgeFontSize, new RectangleF(0, 1, size, size));
        }

        if (lowestBucket is not null && hasError)
        {
            var dotColor = isWarningError
                ? Color.FromArgb(246, 173, 85)
                : Color.FromArgb(252, 129, 129);
            var dotRect = new RectangleF(size - 8.5f, 2.5f, 6f, 6f);
            using var dotBrush = new SolidBrush(dotColor);
            using var dotRing = new Pen(Color.FromArgb(24, 27, 34), 1.0f);
            g.FillEllipse(dotBrush, dotRect);
            g.DrawEllipse(dotRing, dotRect);
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            _ = DestroyIcon(hIcon);
        }
    }

    private static void DrawCenteredLabel(Graphics g, string label, float fontSize, RectangleF rect)
    {
        using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.FromArgb(243, 244, 246));
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };

        g.DrawString(label, font, textBrush, rect, format);
    }

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2f;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
