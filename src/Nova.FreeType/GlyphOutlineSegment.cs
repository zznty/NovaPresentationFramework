using JetBrains.Annotations;
using Nova.Geometry;

namespace Nova.FreeType;

/// <summary>Segment kind emitted by <see cref="FontFace.ExtractOutline"/>.</summary>
[PublicAPI]
public enum GlyphOutlineCommandKind
{
    MoveTo,
    LineTo,
    QuadTo,
    CubicTo
}

/// <summary>One outline drawing command in em-scaled Y-down coordinates (origin at baseline).</summary>
[PublicAPI]
public readonly record struct GlyphOutlineCommand(
    GlyphOutlineCommandKind Kind,
    Point P0,
    Point P1 = default,
    Point P2 = default);
