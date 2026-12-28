using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace LIMORA.Services.Windows;

internal sealed class LimoraMenuRenderer : Forms.ToolStripRenderer
{
    internal static readonly Color Surface = Color.FromArgb(12, 34, 47);
    private static readonly Color Border = Color.FromArgb(55, 91, 105);
    private static readonly Color Text = Color.FromArgb(232, 243, 247);
    private static readonly Color Muted = Color.FromArgb(137, 161, 172);
    private static readonly Color Mint = Color.FromArgb(89, 231, 183);

    internal static int Scale(int value, int dpi) => (int)Math.Round(value * dpi / 96.0);

    internal static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) return path;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(Surface);
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Round(new RectangleF(.5f, .5f, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1), Scale(10, e.ToolStrip.DeviceDpi));
        using var pen = new Pen(Border);
        g.DrawPath(pen, path);
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (item.Enabled && (item.Selected || item.Pressed))
        {
            using var path = Round(new RectangleF(1, 1, item.Width - 2, item.Height - 2), Scale(6, item.Owner?.DeviceDpi ?? 96));
            using var brush = new SolidBrush(Color.FromArgb(item.Pressed ? 85 : 46, Mint));
            g.FillPath(brush, path);
        }
        if (item.Tag as string == "header") return;
        var dpi = item.Owner?.DeviceDpi ?? 96;
        float unit = Scale(18, dpi);
        float x = Scale(9, dpi);
        float y = (item.Height - unit) / 2;
        var checkedItem = item is Forms.ToolStripMenuItem { Checked: true };
        var stateItem = item is Forms.ToolStripMenuItem { CheckOnClick: true } || item.Tag as string == "radio";
        var icon = checkedItem ? "check" : stateItem ? null : item.Tag as string;
        if (icon is null) return;
        var saved = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(unit / 18, unit / 18);
        using var pen = new Pen(!item.Enabled ? Muted : checkedItem ? Mint : Text, 1.55f)
        { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void Line(params PointF[] p) => g.DrawLines(pen, p);
        void L(float a, float b, float c, float d) => g.DrawLine(pen, a, b, c, d);
        void E(float a, float b, float c, float d) => g.DrawEllipse(pen, a, b, c, d);
        void R(float a, float b, float c, float d) => g.DrawRectangle(pen, a, b, c, d);
        switch (icon)
        {
            case "check": Line(new(3, 9), new(7, 13), new(15, 4)); break;
            case "display": R(2, 3, 14, 11); L(6, 16, 12, 16); L(9, 14, 9, 16); break;
            case "position": E(3, 3, 12, 12); E(7, 7, 4, 4); L(9, 1, 9, 4); L(9, 14, 9, 17); break;
            case "calibrate": L(9, 2, 9, 16); L(2, 9, 16, 9); E(5, 5, 8, 8); break;
            case "refresh": g.DrawArc(pen, 3, 3, 12, 12, 35, 285); Line(new(11, 2), new(15, 3), new(14, 7)); break;
            case "history": E(2, 2, 14, 14); L(9, 5, 9, 9); L(9, 9, 12, 11); break;
            case "settings": E(5, 5, 8, 8); E(7, 7, 4, 4); L(9, 1, 9, 4); L(9, 14, 9, 17); L(1, 9, 4, 9); L(14, 9, 17, 9); L(3, 3, 5, 5); L(13, 13, 15, 15); L(3, 15, 5, 13); L(13, 5, 15, 3); break;
            case "update": L(9, 2, 9, 12); Line(new(5, 8), new(9, 12), new(13, 8)); Line(new(3, 13), new(3, 16), new(15, 16), new(15, 13)); break;
            case "startup": g.DrawArc(pen, 3, 3, 12, 12, -55, 290); L(9, 2, 9, 9); break;
            case "exit": Line(new(8, 3), new(3, 3), new(3, 15), new(8, 15)); L(7, 9, 16, 9); Line(new(12, 5), new(16, 9), new(12, 13)); break;
        }
        g.Restore(saved);
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        int dpi = e.Item.Owner?.DeviceDpi ?? 96;
        int left = Scale(e.Item.Tag as string == "header" ? 10 : 34, dpi);
        int right = Scale(22, dpi);
        var bounds = new Rectangle(left, 0, Math.Max(0, e.Item.Width - left - right), e.Item.Height);
        var color = e.Item.Tag as string == "header" ? Mint : e.Item.Enabled ? Text : Muted;
        Forms.TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, bounds, color,
            Forms.TextFormatFlags.Left | Forms.TextFormatFlags.VerticalCenter |
            Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.NoPadding);
    }

    protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
    {
        var r = e.ArrowRectangle;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float x = r.Left + r.Width / 2f, y = r.Top + r.Height / 2f;
        float s = (e.Item?.Owner?.DeviceDpi ?? 96) / 96f;
        using var pen = new Pen(e.Item?.Enabled == false ? Muted : Text, 1.7f * s)
        { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, [new PointF(x - 2 * s, y - 4 * s), new PointF(x + 2 * s, y), new PointF(x - 2 * s, y + 4 * s)]);
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e) { }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        int pad = Scale(10, e.ToolStrip?.DeviceDpi ?? 96);
        int width = e.ToolStrip?.Width ?? 0;
        int y = Scale(3, e.ToolStrip?.DeviceDpi ?? 96);
        using var pen = new Pen(Border);
        e.Graphics.DrawLine(pen, pad, y, Math.Max(pad, width - 2 * pad), y);
    }

    internal static void Apply(Forms.ToolStripDropDownMenu menu, LimoraMenuRenderer renderer)
    {
        menu.Renderer = renderer;
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = false;
        menu.Font = new Font("Segoe UI", 10.125f, FontStyle.Regular, GraphicsUnit.Point);
        menu.Padding = new Forms.Padding(Scale(5, menu.DeviceDpi));
        void Shape()
        {
            if (menu.Width <= 1 || menu.Height <= 1) return;
            using var path = Round(new RectangleF(0, 0, menu.Width, menu.Height), Scale(10, menu.DeviceDpi));
            var previous = menu.Region;
            menu.Region = new Region(path);
            previous?.Dispose();
        }
        menu.SizeChanged += (_, _) => Shape();
        menu.Opening += (_, _) => Shape();
    }
}

internal sealed class LimoraMenuItem : Forms.ToolStripMenuItem
{
    internal LimoraMenuItem(string text, string? icon = null) : base(text) => Tag = icon;

    public override Size GetPreferredSize(Size constrainingSize)
    {
        var size = base.GetPreferredSize(constrainingSize);
        int dpi = Owner?.DeviceDpi ?? 96;
        var textSize = Forms.TextRenderer.MeasureText(Text, Font, Size.Empty,
            Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.NoPadding);
        int width = textSize.Width + LimoraMenuRenderer.Scale(56, dpi);
        return new Size(Math.Max(size.Width, width), Math.Max(size.Height, LimoraMenuRenderer.Scale(32, dpi)));
    }
}
