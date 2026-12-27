using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace AgyQuotaMonitor.App.Theme;

internal sealed class TrayMenuRenderer : Forms.ToolStripProfessionalRenderer
{
    private readonly bool _isDark;
    private readonly Color _textColor;
    private readonly Color _disabledTextColor;
    private readonly Color _separatorColor;
    private readonly Color _accentColor;
    private readonly Color _hoverBgColor;

    public TrayMenuRenderer(bool isDark) : base(new TrayMenuColorTable(isDark))
    {
        _isDark = isDark;
        if (isDark)
        {
            _textColor = Color.FromArgb(243, 244, 246);
            _disabledTextColor = Color.FromArgb(148, 163, 184);
            _separatorColor = Color.FromArgb(50, 56, 70);
            _accentColor = Color.FromArgb(79, 209, 197);
            _hoverBgColor = Color.FromArgb(40, 46, 56);
        }
        else
        {
            _textColor = Color.FromArgb(17, 24, 39);
            _disabledTextColor = Color.FromArgb(107, 114, 128);
            _separatorColor = Color.FromArgb(209, 213, 219);
            _accentColor = Color.FromArgb(15, 118, 110);
            _hoverBgColor = Color.FromArgb(236, 239, 244);
        }

        RoundedEdges = false;
    }

    public static void ApplyTheme(Forms.ContextMenuStrip menu, bool isDark)
    {
        var bg = isDark ? Color.FromArgb(35, 40, 51) : Color.FromArgb(255, 255, 255);
        var fg = isDark ? Color.FromArgb(243, 244, 246) : Color.FromArgb(17, 24, 39);
        var renderer = new TrayMenuRenderer(isDark);

        ApplyToDropDown(menu, renderer, bg, fg);
    }

    private static void ApplyToDropDown(
        Forms.ToolStripDropDown dropDown,
        TrayMenuRenderer renderer,
        Color bg,
        Color fg)
    {
        dropDown.Renderer = renderer;
        dropDown.BackColor = bg;
        dropDown.ForeColor = fg;

        foreach (Forms.ToolStripItem item in dropDown.Items)
        {
            item.BackColor = bg;
            item.ForeColor = fg;

            if (item is Forms.ToolStripMenuItem menuItem && menuItem.HasDropDownItems)
            {
                ApplyToDropDown(menuItem.DropDown, renderer, bg, fg);
            }
        }
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
        {
            return;
        }

        var rect = new Rectangle(4, 1, Math.Max(0, e.Item.Width - 8), Math.Max(0, e.Item.Height - 2));
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        using var brush = new SolidBrush(_hoverBgColor);
        if (rect.Width < 8 || rect.Height < 8)
        {
            e.Graphics.FillRectangle(brush, rect);
            return;
        }

        using var path = CreateRoundedRect(rect, 4);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _textColor : _disabledTextColor;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == false ? _disabledTextColor : _textColor;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = e.ImageRectangle;
        var cx = rect.Left + (rect.Width / 2f);
        var cy = rect.Top + (rect.Height / 2f);

        using var pen = new Pen(_accentColor, 2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        var p1 = new PointF(cx - 4.5f, cy);
        var p2 = new PointF(cx - 1.2f, cy + 3.2f);
        var p3 = new PointF(cx + 4.8f, cy - 3.2f);
        g.DrawLines(pen, [p1, p2, p3]);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        var y = e.Item.Height / 2;
        using var pen = new Pen(_separatorColor, 1f);
        e.Graphics.DrawLine(pen, 8, y, Math.Max(8, e.Item.Width - 8), y);
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        var borderColor = _isDark ? Color.FromArgb(62, 70, 86) : Color.FromArgb(203, 213, 225);
        using var pen = new Pen(borderColor, 1f);
        var rect = new Rectangle(0, 0, Math.Max(0, e.ToolStrip.Width - 1), Math.Max(0, e.ToolStrip.Height - 1));
        e.Graphics.DrawRectangle(pen, rect);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class TrayMenuColorTable : Forms.ProfessionalColorTable
    {
        private readonly Color _surface;
        private readonly Color _border;
        private readonly Color _hover;
        private readonly Color _separator;

        public TrayMenuColorTable(bool isDark)
        {
            if (isDark)
            {
                _surface = Color.FromArgb(35, 40, 51);
                _border = Color.FromArgb(62, 70, 86);
                _hover = Color.FromArgb(40, 46, 56);
                _separator = Color.FromArgb(50, 56, 70);
            }
            else
            {
                _surface = Color.FromArgb(255, 255, 255);
                _border = Color.FromArgb(203, 213, 225);
                _hover = Color.FromArgb(236, 239, 244);
                _separator = Color.FromArgb(209, 213, 219);
            }
        }

        public override Color ToolStripDropDownBackground => _surface;
        public override Color ImageMarginGradientBegin => _surface;
        public override Color ImageMarginGradientMiddle => _surface;
        public override Color ImageMarginGradientEnd => _surface;
        public override Color MenuBorder => _border;
        public override Color MenuItemBorder => _hover;
        public override Color MenuItemSelected => _hover;
        public override Color MenuItemSelectedGradientBegin => _hover;
        public override Color MenuItemSelectedGradientEnd => _hover;
        public override Color MenuItemPressedGradientBegin => _hover;
        public override Color MenuItemPressedGradientMiddle => _hover;
        public override Color MenuItemPressedGradientEnd => _hover;
        public override Color SeparatorDark => _separator;
        public override Color SeparatorLight => _surface;
        public override Color CheckBackground => Color.Transparent;
        public override Color CheckSelectedBackground => Color.Transparent;
        public override Color CheckPressedBackground => Color.Transparent;
    }
}
