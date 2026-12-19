using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace CodexLocalBridge.Windows.Tray;

internal sealed class TrayMenuStyle : IDisposable
{
    private readonly ContextMenuStrip _menu;
    private readonly Dictionary<ToolStripItem, string> _icons = [];
    private readonly List<Image> _images = [];
    private readonly Font _font = new("Segoe UI", 10f);
    private readonly Font _headingFont = new("Segoe UI", 10f, FontStyle.Bold);
    private (bool Dark, bool HighContrast)? _appearance;

    public TrayMenuStyle(ContextMenuStrip menu)
    {
        _menu = menu;
    }

    public void SetIcon(ToolStripItem item, string kind)
    {
        _icons[item] = kind;
    }

    public void Refresh()
    {
        var highContrast = SystemInformation.HighContrast;
        var dark = !highContrast && IsDarkTheme();
        if (_appearance == (dark, highContrast))
            return;
        _appearance = (dark, highContrast);
        var palette = TrayMenuPalette.Create(dark, highContrast);
        var renderer = highContrast ? (ToolStripRenderer)new ToolStripSystemRenderer() : new TrayMenuRenderer(palette);
        foreach (var item in _icons.Keys)
            item.Image = null;
        foreach (var image in _images)
            image.Dispose();
        _images.Clear();
        Configure(_menu, renderer, palette, true);
        foreach (var (item, kind) in _icons)
        {
            var image = CreateIcon(kind, kind == "exit" ? palette.Danger : palette.Icon);
            _images.Add(image);
            item.Image = image;
        }
        _menu.Invalidate();
    }

    private void Configure(ToolStripDropDownMenu menu, ToolStripRenderer renderer, TrayMenuPalette palette, bool root)
    {
        menu.Renderer = renderer;
        menu.Font = _font;
        menu.BackColor = palette.Background;
        menu.ForeColor = palette.Text;
        menu.ShowImageMargin = true;
        menu.ShowCheckMargin = false;
        menu.ImageScalingSize = new Size(20, 20);
        menu.Padding = new Padding(5, 6, 5, 6);
        menu.MinimumSize = new Size(root ? 278 : 248, 0);
        foreach (ToolStripItem item in menu.Items)
        {
            item.ForeColor = palette.Text;
            if (item is ToolStripSeparator)
                continue;
            item.Padding = new Padding(4, 5, 10, 5);
            item.Font = item.Name == "TrayHeading" ? _headingFont : _font;
            if (item.Name == "TrayExit")
                item.ForeColor = palette.Danger;
            if (item is ToolStripMenuItem { HasDropDownItems: true, DropDown: ToolStripDropDownMenu child })
                Configure(child, renderer, palette, false);
        }
    }

    private static bool IsDarkTheme()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int value && value == 0;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static Bitmap CreateIcon(string kind, Color color)
    {
        var bitmap = new Bitmap(40, 40);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.ScaleTransform(2, 2);
        using var pen = new Pen(color, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (kind)
        {
            case "dashboard":
                graphics.DrawRectangle(pen, 2, 3, 16, 13);
                graphics.DrawLine(pen, 2, 7, 18, 7);
                graphics.DrawLine(pen, 8, 7, 8, 16);
                break;
            case "backend":
                graphics.DrawRectangle(pen, 4, 4, 12, 12);
                graphics.DrawRectangle(pen, 8, 8, 4, 4);
                for (var index = 6; index <= 14; index += 4)
                {
                    graphics.DrawLine(pen, index, 2, index, 4);
                    graphics.DrawLine(pen, index, 16, index, 18);
                    graphics.DrawLine(pen, 2, index, 4, index);
                    graphics.DrawLine(pen, 16, index, 18, index);
                }
                break;
            case "restart":
                graphics.DrawArc(pen, 3, 3, 14, 14, -65, 305);
                graphics.DrawLines(pen, [new PointF(17.5f, 3), new PointF(17.5f, 8), new PointF(12.5f, 8)]);
                break;
            case "start":
                graphics.DrawPolygon(pen, [new Point(5, 3), new Point(17, 10), new Point(5, 17)]);
                break;
            case "stop":
                graphics.DrawRectangle(pen, 4, 4, 12, 12);
                break;
            case "settings":
                for (var index = 4; index <= 16; index += 6)
                    graphics.DrawLine(pen, 3, index, 17, index);
                graphics.DrawRectangle(pen, 6, 2, 2, 4);
                graphics.DrawRectangle(pen, 12, 8, 2, 4);
                graphics.DrawRectangle(pen, 8, 14, 2, 4);
                break;
            case "folder":
                graphics.DrawPolygon(pen, [new Point(2, 5), new Point(8, 5), new Point(10, 7), new Point(18, 7), new Point(18, 16), new Point(2, 16)]);
                break;
            case "exit":
                graphics.DrawLines(pen, [new Point(9, 3), new Point(3, 3), new Point(3, 17), new Point(9, 17)]);
                graphics.DrawLine(pen, 8, 10, 18, 10);
                graphics.DrawLines(pen, [new Point(14, 6), new Point(18, 10), new Point(14, 14)]);
                break;
            default:
                graphics.DrawEllipse(pen, 5, 5, 10, 10);
                break;
        }
        return bitmap;
    }

    public void Dispose()
    {
        foreach (var item in _icons.Keys)
            item.Image = null;
        foreach (var image in _images)
            image.Dispose();
        _font.Dispose();
        _headingFont.Dispose();
    }
}
