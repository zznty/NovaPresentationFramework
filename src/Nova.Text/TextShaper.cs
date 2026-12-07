using JetBrains.Annotations;
using Nova.FontConfig;
using Nova.FreeType;
using Nova.Geometry;
using Nova.HarfBuzz;

namespace Nova.Text;

/// <summary>Resolves families, opens faces, and shapes runs. Assigns <see cref="Typeface.FaceId"/> values.</summary>
[PublicAPI]
public sealed class TextShaper : IDisposable
{
    private const int StackShapeCapacity = 1024;

    private readonly FontConfigLibrary _fontConfig = new();
    private readonly FreeTypeLibrary _freeType = new();
    private readonly Dictionary<FontQuery, Typeface> _typefaces = [];
    private readonly Dictionary<uint, HarfBuzzShaper> _shapers = [];
    private uint _nextFaceId = 1;
    private bool _disposed;

    public Typeface Resolve(FontQuery query)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_typefaces.TryGetValue(query, out Typeface? typeface))
        {
            return typeface;
        }

        FontMatch match = _fontConfig.Match(query);
        FontFace face = _freeType.OpenFace(match.FilePath, match.FaceIndex);
        typeface = new Typeface(_nextFaceId++, face, match);
        _typefaces.Add(query, typeface);
        return typeface;
    }

    public int Shape(Typeface typeface, ReadOnlySpan<char> text, double pixelSize, ShapeOptions options, Span<PositionedGlyph> destination)
    {
        ArgumentNullException.ThrowIfNull(typeface);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (text.IsEmpty)
        {
            return 0;
        }

        if (!_shapers.TryGetValue(typeface.FaceId, out HarfBuzzShaper? shaper))
        {
            typeface.Face.SetPixelSize(pixelSize);
            shaper = new HarfBuzzShaper(typeface.Face);
            _shapers.Add(typeface.FaceId, shaper);
        }

        int scratchCapacity = Math.Max(destination.Length, text.Length * 2);
        Span<ShapedGlyph> shaped = scratchCapacity <= StackShapeCapacity
            ? stackalloc ShapedGlyph[StackShapeCapacity]
            : new ShapedGlyph[scratchCapacity];

        int count = shaper.Shape(text, pixelSize, options, shaped);
        int written = Math.Min(count, destination.Length);
        int quantized = Math.Max(1, (int)Math.Round(pixelSize, MidpointRounding.AwayFromZero));
        Point origin = Point.Origin;
        for (int i = 0; i < written; i++)
        {
            ShapedGlyph item = shaped[i];
            destination[i] = new PositionedGlyph(
                new GlyphId(typeface.FaceId, item.GlyphIndex, quantized),
                new Point(origin.X + item.Offset.X, origin.Y + item.Offset.Y),
                item.Advance);
            origin = new Point(origin.X + item.Advance.Width, origin.Y + item.Advance.Height);
        }

        return written;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (HarfBuzzShaper shaper in _shapers.Values)
        {
            shaper.Dispose();
        }

        _shapers.Clear();
        foreach (Typeface typeface in _typefaces.Values)
        {
            typeface.Dispose();
        }

        _typefaces.Clear();
        _freeType.Dispose();
        _fontConfig.Dispose();
    }
}
