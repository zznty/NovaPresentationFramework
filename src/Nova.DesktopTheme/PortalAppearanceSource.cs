namespace Nova.DesktopTheme;

/// <summary>
/// xdg-desktop-portal <c>org.freedesktop.appearance</c> — the cross-desktop canonical source
/// for the dark/light preference and the real accent color (a float RGB triple; NOT the
/// coarse symbolic name that <c>gsettings accent-color</c> returns on KDE). Tests inject a
/// canned <see cref="Func{T1,T2,TResult}"/>; production wraps the hand-rolled BCL DBus
/// client. The read delegate must not throw; a failing read yields an empty contribution.
/// </summary>
public sealed class PortalAppearanceSource : IThemeSource
{
    private readonly Func<string, string, object?>? _read;
    private readonly bool _useBatchSession;

    public PortalAppearanceSource(Func<string, string, object?> read)
    {
        _read = read;
    }

    internal PortalAppearanceSource()
    {
        _useBatchSession = true;
    }

    public string Name => "portal";

    public ThemeData Load()
    {
        var data = new ThemeData();
        object? schemeVal;
        object? accentVal;
        object? contrastVal;
        if (_useBatchSession)
        {
            Dictionary<string, object?> batch = DbusConnection.TryReadAppearanceKeys(
                "org.freedesktop.appearance",
                ["color-scheme", "accent-color", "contrast"]);
            _ = batch.TryGetValue("color-scheme", out schemeVal);
            _ = batch.TryGetValue("accent-color", out accentVal);
            _ = batch.TryGetValue("contrast", out contrastVal);
        }
        else
        {
            schemeVal = Read("color-scheme");
            accentVal = Read("accent-color");
            contrastVal = Read("contrast");
        }

        if (schemeVal is uint scheme)
        {
            data.IsDark = scheme == 1;
        }

        if (contrastVal is uint contrast)
        {
            data.IsHighContrast = contrast == 1;
        }

        if (accentVal is (double r, double g, double b))
        {
            data.AccentColorRef = new RgbColor(ToByte(r), ToByte(g), ToByte(b)).ToColorRef();
        }
        else if (accentVal is double[] { Length: 3 } arr)
        {
            data.AccentColorRef = new RgbColor(ToByte(arr[0]), ToByte(arr[1]), ToByte(arr[2])).ToColorRef();
        }

        return data;
    }

    private object? Read(string key)
    {
        try
        {
            return _read?.Invoke("org.freedesktop.appearance", key);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private static byte ToByte(double channel)
    {
        double clamped = Math.Clamp(channel, 0.0, 1.0);
        return (byte)Math.Round(clamped * 255.0, MidpointRounding.AwayFromZero);
    }
}
