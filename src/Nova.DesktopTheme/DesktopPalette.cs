using Nova.SystemTheme;

namespace Nova.DesktopTheme;

/// <summary>
/// Normalized desktop palette after merging the fallback chain. Only slots some source (or
/// bevel synthesis) actually defined are present; the provider falls back to the Classic
/// defaults for everything else, so the palette never fabricates values.
/// </summary>
public sealed class DesktopPalette(
    IReadOnlyDictionary<int, int> colors,
    SystemFontMetrics? font,
    int? pixelsPerInch,
    int? accentColorRef,
    bool? isDark,
    bool? isHighContrast = null)
{
    private readonly Dictionary<int, int> _colors = [with(colors)];

    /// <summary>Colors keyed by <see cref="SystemColorIndex"/>, values in Win32 COLORREF format.</summary>
    public IReadOnlyDictionary<int, int> Colors => _colors;

    /// <summary>Desktop font, or <c>null</c> when no source defined one.</summary>
    public SystemFontMetrics? Font { get; } = font;

    public int? PixelsPerInch { get; } = pixelsPerInch;

    /// <summary>Accent color in Win32 COLORREF format, or <c>null</c> when unknown.</summary>
    public int? AccentColorRef { get; } = accentColorRef;

    public bool? IsDark { get; } = isDark;

    public bool? IsHighContrast { get; } = isHighContrast;

    /// <summary>True when no source produced any color, font, DPI, accent, dark-mode, or high-contrast preference.</summary>
    public bool IsEmpty => _colors.Count == 0 && Font is null && PixelsPerInch is null && AccentColorRef is null && IsDark is null && IsHighContrast is null;

    /// <summary>Gets a defined slot's COLORREF. Returns <c>false</c> when the slot is not backed by a source.</summary>
    public bool TryGetColor(int systemColorIndex, out int colorRef)
    {
        return _colors.TryGetValue(systemColorIndex, out colorRef);
    }

    /// <summary>NONCLIENTMETRICS with the desktop font and DPI-scaled Classic chrome metrics.</summary>
    public static NonClientMetrics ToNonClientMetrics(SystemFontMetrics font, int pixelsPerInch = 96)
    {
        int Scale(int v) => pixelsPerInch == 96
            ? v
            : Math.Max(1, (int)Math.Round(v * (pixelsPerInch / 96.0), MidpointRounding.AwayFromZero));

        return new NonClientMetrics(
            borderWidth: Scale(1),
            scrollWidth: Scale(17),
            scrollHeight: Scale(17),
            captionWidth: Scale(36),
            captionHeight: Scale(23),
            smallCaptionWidth: Scale(22),
            smallCaptionHeight: Scale(22),
            menuWidth: Scale(17),
            menuHeight: Scale(20),
            captionFont: font,
            smallCaptionFont: font,
            menuFont: font,
            statusFont: font,
            messageFont: font);
    }
}
