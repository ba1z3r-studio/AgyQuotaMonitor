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

    public static Icon CreateQuotaIcon(QuotaSnapshot? snapshot, bool isLoading, bool hasError)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        var lowestBucket = snapshot?.GetLowestFiveHourBucket();
        Color accentColor;
        string label;

        if (lowestBucket is not null)
        {
            accentColor = lowestBucket.HealthStatus switch
            {
                QuotaHealthStatus.Critical => Color.FromArgb(252, 129, 129),
                QuotaHealthStatus.Low => Color.FromArgb(246, 173, 85),
                _ => Color.FromArgb(79, 209, 197)
            };
            label = lowestBucket.RemainingPercent.ToString();
        }
        else if (hasError)
        {
            accentColor = Color.FromArgb(252, 129, 129);
            label = "!";
        }
        else
        {
            accentColor = Color.FromArgb(148, 163, 184);
            label = isLoading ? ".." : "--";
        }

        using var bgBrush = new SolidBrush(Color.FromArgb(24, 27, 34));
        using var borderPen = new Pen(accentColor, 2.5f);
        using var path = CreateRoundedRect(new RectangleF(1.5f, 1.5f, size - 3f, size - 3f), 6.5f);

        g.FillPath(bgBrush, path);
        g.DrawPath(borderPen, path);

        var fontSize = label.Length >= 3 ? 10.5f : 13.0f;
        using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.FromArgb(243, 244, 246));
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };

        var textRect = new RectangleF(0, 1, size, size);
        g.DrawString(label, font, textBrush, textRect, format);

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
