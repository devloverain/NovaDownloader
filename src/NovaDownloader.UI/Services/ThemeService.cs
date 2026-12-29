using System.Windows;
using System.Windows.Media;

namespace NovaDownloader.UI.Services;

/// <summary>
/// Live Dark/Light theme and 6-accent color switcher updating application resource brushes.
/// </summary>
public static class ThemeService
{
    public static IReadOnlyList<(string Name, string Hex)> AccentPresets { get; } =
    [
        ("Cyan", "#22D3EE"),
        ("Blue", "#3B82F6"),
        ("Purple", "#A855F7"),
        ("Emerald", "#10B981"),
        ("Rose", "#F43F5E"),
        ("Amber", "#F59E0B")
    ];

    public static void ApplyTheme(bool lightMode, string? accentHex = null)
    {
        var app = Application.Current;
        if (app == null) return;

        var res = app.Resources;
        var resolvedHex = string.IsNullOrWhiteSpace(accentHex) ? "#22D3EE" : accentHex;
        var accentColor = (Color)ColorConverter.ConvertFromString(resolvedHex);
        res["AccentCyan"] = new SolidColorBrush(accentColor);

        if (lightMode)
        {
            res["TitleBarBg"] = Brush("#E2E8F0");
            res["ToolbarBg"] = Brush("#F1F5F9");
            res["SidebarBg"] = Brush("#F8FAFC");
            res["GridBg"] = Brush("#FFFFFF");
            res["GridAltRowBg"] = Brush("#F8FAFC");
            res["GridHoverBg"] = Brush("#E2E8F0");
            res["GridSelectedBg"] = Brush("#BFDBFE");
            res["BorderSubtle"] = Brush("#CBD5E1");
            res["TextPrimary"] = Brush("#0F172A");
            res["TextSecondary"] = Brush("#475569");
            res["TextMuted"] = Brush("#64748B");
        }
        else
        {
            res["TitleBarBg"] = Brush("#14161D");
            res["ToolbarBg"] = Brush("#1E1E24");
            res["SidebarBg"] = Brush("#18181D");
            res["GridBg"] = Brush("#1F1F26");
            res["GridAltRowBg"] = Brush("#23232B");
            res["GridHoverBg"] = Brush("#2A2D38");
            res["GridSelectedBg"] = Brush("#1E3A5F");
            res["BorderSubtle"] = Brush("#2B2E3B");
            res["TextPrimary"] = Brush("#F1F5F9");
            res["TextSecondary"] = Brush("#94A3B8");
            res["TextMuted"] = Brush("#64748B");
        }
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}
