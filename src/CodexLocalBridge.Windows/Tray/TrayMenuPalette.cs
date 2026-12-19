namespace CodexLocalBridge.Windows.Tray;

internal sealed record TrayMenuPalette(Color Background, Color Text, Color Muted, Color Icon, Color Selected, Color Border, Color Danger, Color Success)
{
    public static TrayMenuPalette Create(bool dark, bool highContrast)
    {
        if (highContrast)
            return new(SystemColors.Menu, SystemColors.MenuText, SystemColors.GrayText, SystemColors.MenuText, SystemColors.Highlight, SystemColors.WindowFrame, SystemColors.MenuText, SystemColors.MenuText);
        return dark
            ? new(Color.FromArgb(25, 29, 39), Color.FromArgb(235, 238, 248), Color.FromArgb(155, 166, 189), Color.FromArgb(169, 176, 255), Color.FromArgb(49, 56, 83), Color.FromArgb(59, 66, 87), Color.FromArgb(251, 150, 153), Color.FromArgb(102, 213, 158))
            : new(Color.FromArgb(250, 251, 254), Color.FromArgb(34, 41, 58), Color.FromArgb(98, 109, 133), Color.FromArgb(79, 83, 169), Color.FromArgb(229, 232, 247), Color.FromArgb(217, 222, 234), Color.FromArgb(170, 45, 54), Color.FromArgb(25, 126, 78));
    }
}
