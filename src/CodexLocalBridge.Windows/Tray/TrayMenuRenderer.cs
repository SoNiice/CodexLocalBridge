using System.Drawing.Drawing2D;

namespace CodexLocalBridge.Windows.Tray;

internal sealed class TrayMenuRenderer(TrayMenuPalette palette) : ToolStripProfessionalRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(palette.Background);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(palette.Background);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(palette.Border);
        var bounds = e.ToolStrip.ClientRectangle;
        bounds.Width--;
        bounds.Height--;
        if (bounds.Width > 0 && bounds.Height > 0)
            e.Graphics.DrawRectangle(pen, bounds);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
            return;
        var bounds = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        if (bounds.Width < 12 || bounds.Height < 12)
            return;
        var mode = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Rounded(bounds, 6);
        using var brush = new SolidBrush(palette.Selected);
        e.Graphics.FillPath(brush, path);
        e.Graphics.SmoothingMode = mode;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item is not { } item)
        {
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, palette.Text, e.TextFormat);
            return;
        }
        e.TextColor = item.Name switch
        {
            "TrayHeading" => palette.Text,
            "BridgeStatus" when item.Text?.StartsWith("Bridge: failed", StringComparison.Ordinal) == true => palette.Danger,
            "BackendStatus" when item.Text?.EndsWith("/ reachable", StringComparison.Ordinal) == true => palette.Success,
            "TrayExit" when item.Enabled => palette.Danger,
            _ => item.Enabled ? palette.Text : palette.Muted
        };
        var contentBounds = e.Item.ContentRectangle;
        var textRectangle = e.TextRectangle;
        var textSize = TextRenderer.MeasureText(e.Text, e.TextFont);
        if (textSize.Height < contentBounds.Height)
        {
            textRectangle.Y = contentBounds.Y + (contentBounds.Height - textSize.Height) / 2;
        }
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, textRectangle, e.TextColor, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? palette.Icon : palette.Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(palette.Border);
        var middle = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 12, middle, Math.Max(12, e.Item.Width - 12), middle);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var bounds = e.ImageRectangle;
        if (bounds.Width < 10 || bounds.Height < 10)
            return;
        using var pen = new Pen(palette.Icon, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        var mode = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, [new PointF(bounds.Left + bounds.Width * .22f, bounds.Top + bounds.Height * .51f), new PointF(bounds.Left + bounds.Width * .43f, bounds.Top + bounds.Height * .72f), new PointF(bounds.Left + bounds.Width * .78f, bounds.Top + bounds.Height * .29f)]);
        e.Graphics.SmoothingMode = mode;
    }

    private static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
