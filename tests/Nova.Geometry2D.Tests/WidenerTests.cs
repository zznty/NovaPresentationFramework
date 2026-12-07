using Nova.Geometry;

namespace Nova.Geometry2D.Tests;

public sealed class WidenerTests
{
    private static readonly PenStyle FlatPen2 = new(2, PenLineJoin.Miter, PenLineCap.Flat, PenLineCap.Flat);

    [Fact]
    public void WidenOpen_HorizontalLine_FlatCaps_ExactOutlineRect()
    {
        Contour outline = Widener.WidenOpen([new Point(0, 0), new Point(10, 0)], FlatPen2);

        Assert.True(outline.IsClosed);
        Rect bounds = outline.Bounds();
        // Stroke thickness 2: the outline is exactly [0,10] x [-1,1].
        Assert.Equal(0, bounds.X);
        Assert.Equal(-1, bounds.Y, 6);
        Assert.Equal(10, bounds.Width);
        Assert.Equal(2, bounds.Height, 6);
    }

    [Fact]
    public void WidenOpen_HorizontalLine_SquareCaps_ExtendHalfThickness()
    {
        var pen = new PenStyle(2, PenLineJoin.Miter, PenLineCap.Square, PenLineCap.Square);
        Contour outline = Widener.WidenOpen([new Point(0, 0), new Point(10, 0)], pen);

        Rect bounds = outline.Bounds();
        // Square caps extend half the thickness past each endpoint.
        Assert.Equal(-1, bounds.X, 6);
        Assert.Equal(-1, bounds.Y, 6);
        Assert.Equal(12, bounds.Width);
        Assert.Equal(2, bounds.Height, 6);
    }

    [Fact]
    public void WidenOpen_HorizontalLine_RoundCaps_ArcReachesHalfThickness()
    {
        var pen = new PenStyle(2, PenLineJoin.Miter, PenLineCap.Round, PenLineCap.Round);
        Contour outline = Widener.WidenOpen([new Point(0, 0), new Point(10, 0)], pen);

        Rect bounds = outline.Bounds();
        Assert.Equal(-1, bounds.X, 6);
        Assert.Equal(-1, bounds.Y, 6);
        Assert.Equal(12, bounds.Width);
        Assert.Equal(2, bounds.Height, 6);
    }

    [Fact]
    public void WidenOpen_SlantedLine_BoundsCoverBothEndpoints()
    {
        Contour outline = Widener.WidenOpen([new Point(0, 0), new Point(10, 10)], FlatPen2);

        Rect bounds = outline.Bounds();
        Assert.True(bounds.Left <= 0 && bounds.Top <= 0, "outline must cover the start point");
        Assert.True(bounds.Right >= 10 && bounds.Bottom >= 10, "outline must cover the end point");
        // Thickness 2 over a 45-degree line adds sqrt(2)~1.414 of reach in each axis.
        Assert.True(bounds.Left >= -1.5 && bounds.Top >= -1.5);
        Assert.True(bounds.Right <= 11.5 && bounds.Bottom <= 11.5);
    }

    [Fact]
    public void WidenClosed_Square_RingHasExactOuterAndInnerBounds()
    {
        (Contour outer, Contour? inner) = Widener.WidenClosed(
            [new Point(0, 0), new Point(10, 0), new Point(10, 10), new Point(0, 10)],
            FlatPen2);

        Rect outerBounds = outer.Bounds();
        Assert.Equal(-1, outerBounds.X, 6);
        Assert.Equal(-1, outerBounds.Y, 6);
        Assert.Equal(12, outerBounds.Width);
        Assert.Equal(12, outerBounds.Height, 6);

        Assert.NotNull(inner);
        Rect innerBounds = inner.Bounds();
        Assert.Equal(1, innerBounds.X, 6);
        Assert.Equal(1, innerBounds.Y, 6);
        Assert.Equal(8, innerBounds.Width);
        Assert.Equal(8, innerBounds.Height, 6);
    }

    [Fact]
    public void WidenClosed_ThinContour_DropsCollapsedInnerLoop()
    {
        // 1-wide contour stroked with thickness 2: the inner loop cannot exist.
        (Contour outer, Contour? inner) = Widener.WidenClosed(
            [new Point(0, 0), new Point(1, 0), new Point(1, 10), new Point(0, 10)],
            FlatPen2);

        Assert.True(outer.ReadOnlySpan.Length >= 3);
        Assert.Null(inner);
    }

    [Fact]
    public void WidenOpen_RightAngleJoin_MiterReachesPastCorner()
    {
        // L-shape: (0,0)->(10,0)->(10,10), miter join, thickness 2.
        Contour outline = Widener.WidenOpen([new Point(0, 0), new Point(10, 0), new Point(10, 10)], FlatPen2);

        Rect bounds = outline.Bounds();
        // The mitered outer corner is at (11, -1); the vertical band reaches y=10.
        Assert.Equal(0, bounds.X);
        Assert.Equal(-1, bounds.Y, 6);
        Assert.True(bounds.Right is >= 11 and <= 11.01, $"right={bounds.Right}");
        Assert.Equal(11, bounds.Height, 6);
    }

    [Fact]
    public void WidenClosed_RoundJoin_EmitsArcVerticesAroundOuterCorners()
    {
        Point[] square = [new Point(0, 0), new Point(20, 0), new Point(20, 20), new Point(0, 20)];
        var miterPen = new PenStyle(4, PenLineJoin.Miter, PenLineCap.Flat, PenLineCap.Flat);
        var roundPen = new PenStyle(4, PenLineJoin.Round, PenLineCap.Flat, PenLineCap.Flat);
        var bevelPen = new PenStyle(4, PenLineJoin.Bevel, PenLineCap.Flat, PenLineCap.Flat);

        (Contour miterOuter, _) = Widener.WidenClosed(square, miterPen);
        (Contour roundOuter, _) = Widener.WidenClosed(square, roundPen);
        (Contour bevelOuter, _) = Widener.WidenClosed(square, bevelPen);

        Assert.Equal(4, miterOuter.ReadOnlySpan.Length);
        Assert.Equal(8, bevelOuter.ReadOnlySpan.Length);
        Assert.True(roundOuter.ReadOnlySpan.Length > bevelOuter.ReadOnlySpan.Length,
            $"round join should emit arc subdivisions (got {roundOuter.ReadOnlySpan.Length} vs bevel {bevelOuter.ReadOnlySpan.Length})");
    }

    [Fact]
    public void DashContour_SplitsOpenAndClosedPolylinesWithOffsetAndOddPatterns()
    {
        // 100px line, thickness 10, dash [2, 2] -> 20px on, 20px off -> 3 dashes: [0..20], [40..60], [80..100].
        IReadOnlyList<Contour> dashes = Widener.DashContour([new Point(0, 0), new Point(100, 0)], isClosed: false, 10, [2, 2], 0);
        Assert.Equal(3, dashes.Count);
        Assert.Equal(0, dashes[0].ReadOnlySpan[0].X, 4);
        Assert.Equal(20, dashes[0].ReadOnlySpan[^1].X, 4);
        Assert.Equal(40, dashes[1].ReadOnlySpan[0].X, 4);
        Assert.Equal(60, dashes[1].ReadOnlySpan[^1].X, 4);

        // Odd dash pattern [1] repeats as [1, 1] -> 10 on, 10 off over 40px -> 2 dashes.
        IReadOnlyList<Contour> odd = Widener.DashContour([new Point(0, 0), new Point(40, 0)], isClosed: false, 10, [1], 0);
        Assert.Equal(2, odd.Count);

        // Closed square perimeter = 80px, thickness 10, [1, 1] -> 4 dashes.
        IReadOnlyList<Contour> closed = Widener.DashContour(
            [new Point(0, 0), new Point(20, 0), new Point(20, 20), new Point(0, 20)],
            isClosed: true,
            10,
            [1, 1],
            0);
        Assert.Equal(4, closed.Count);
    }

    [Fact]
    public void WidenOpen_HairpinBevelsAndGentleCornerMiters()
    {
        var pen = new PenStyle(2, PenLineJoin.Miter, PenLineCap.Flat, PenLineCap.Flat, miterLimit: 10);

        // Sharp hairpin (~5.7 deg interior angle -> miterRatio ~ 20 > 10): must bevel, no needle past ~11.
        Contour hairpin = Widener.WidenOpen([new Point(0, 0), new Point(10, 0), new Point(0, 1)], pen);
        Rect hairpinBounds = hairpin.Bounds();
        Assert.True(hairpinBounds.Right <= 11.5, $"hairpin should bevel, got right={hairpinBounds.Right}");

        // Nearly straight bend (~179 deg interior angle -> miterRatio ~ 1.0 <= 10): must miter (1 vertex per side, 6 total).
        Contour gentle = Widener.WidenOpen([new Point(0, 0), new Point(10, 0), new Point(20, 0.2)], pen);
        Assert.Equal(6, gentle.ReadOnlySpan.Length);
    }
}
