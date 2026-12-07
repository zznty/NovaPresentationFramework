using JetBrains.Annotations;
using Nova.Geometry;

namespace Nova.Sdl;

[PublicAPI]
public readonly struct SdlEvent(
    SdlEventKind kind,
    WindowHandle window,
    Point position,
    Vector delta,
    MouseButton mouseButton,
    uint keyScanCode,
    string? text,
    bool isRepeat = false,
    uint hardwareScanCode = 0) : IEquatable<SdlEvent>
{
    public SdlEventKind Kind { get; } = kind;
    public WindowHandle Window { get; } = window;
    public Point Position { get; } = position;
    public Vector Delta { get; } = delta;
    public MouseButton MouseButton { get; } = mouseButton;
    public uint KeyScanCode { get; } = keyScanCode;
    public string? Text { get; } = text;
    public bool IsRepeat { get; } = isRepeat;
    public uint HardwareScanCode { get; } = hardwareScanCode;

    public static SdlEvent Quit()
    {
        return new SdlEvent(SdlEventKind.Quit, WindowHandle.Invalid, Point.Origin, Vector.Zero, default, 0, null);
    }

    public bool Equals(SdlEvent other)
    {
        return Kind == other.Kind
            && Window == other.Window
            && Position == other.Position
            && Delta == other.Delta
            && MouseButton == other.MouseButton
            && KeyScanCode == other.KeyScanCode
            && Text == other.Text
            && IsRepeat == other.IsRepeat
            && HardwareScanCode == other.HardwareScanCode;
    }

    public override bool Equals(object? obj)
    {
        return obj is SdlEvent other && Equals(other);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        hash.Add(Window);
        hash.Add(Position);
        hash.Add(Delta);
        hash.Add(MouseButton);
        hash.Add(KeyScanCode);
        hash.Add(Text);
        hash.Add(IsRepeat);
        hash.Add(HardwareScanCode);
        return hash.ToHashCode();
    }

    public static bool operator ==(SdlEvent left, SdlEvent right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(SdlEvent left, SdlEvent right)
    {
        return !left.Equals(right);
    }
}
