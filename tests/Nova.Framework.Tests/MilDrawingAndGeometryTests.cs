using System.Windows;
using System.Windows.Media;

namespace Nova.Framework.Tests;

public sealed partial class WindowTextBlockTests
{
    [Fact]
    public void GeometryGroup_AndCombinedGeometry_RenderPixels()
    {
        // GeometryGroup (EvenOdd): concentric rects leave (32, 32) hollow, ring (10, 10) red.
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(new Rect(4, 4, 56, 56)));
        group.Children.Add(new RectangleGeometry(new Rect(20, 20, 24, 24)));

        byte[] groupPx = RenderToBytes(64, 64, dc => dc.DrawGeometry(Brushes.Red, null, group));
        Assert.Equal(255, groupPx[(((10 * 64) + 10) * 4) + 2]);
        Assert.Equal(0, groupPx[(((32 * 64) + 32) * 4) + 3]);

        // CombinedGeometry Exclude: [0,0..48,48] minus [24,0..48,48] -> left half blue, right half transparent.
        var combined = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(0, 0, 48, 48)),
            new RectangleGeometry(new Rect(24, 0, 24, 48)));

        byte[] combinedPx = RenderToBytes(64, 64, dc => dc.DrawGeometry(Brushes.Blue, null, combined));
        Assert.Equal(255, combinedPx[(((24 * 64) + 12) * 4)]);     // B=255 at (12, 24)
        Assert.Equal(0, combinedPx[(((24 * 64) + 36) * 4) + 3]);   // A=0 at (36, 24)
    }

    [Fact]
    public void SkewTransform_SkewsRenderedGeometry()
    {
        // 16x32 rect at (0, 0) skewed 45 deg in X -> bottom y=28 shifts right by +28 -> x=32..44 is red, x=4 is empty.
        byte[] skewedPx = RenderToBytes(64, 32, dc =>
        {
            dc.PushTransform(new SkewTransform(45, 0));
            dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 16, 32));
            dc.Pop();
        });

        Assert.Equal(0, skewedPx[(((28 * 64) + 4) * 4) + 3]);     // shifted right out of x=4 at y=28
        Assert.Equal(255, skewedPx[(((28 * 64) + 36) * 4) + 2]);  // landed at x=36, y=28
    }

    [Fact]
    public void DrawDrawing_DrawingImage_AndDrawingBrush_RenderContent()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Lime, null, new RectangleGeometry(new Rect(0, 0, 32, 32))));
        group.Children.Add(new GeometryDrawing(Brushes.Blue, null, new RectangleGeometry(new Rect(16, 16, 16, 16))));

        // 1. Direct DrawDrawing
        byte[] drawPx = RenderToBytes(64, 64, dc => dc.DrawDrawing(group));
        Assert.Equal(255, drawPx[(((8 * 64) + 8) * 4) + 1]);   // Lime at (8, 8)
        Assert.Equal(255, drawPx[(((24 * 64) + 24) * 4)]);     // Blue at (24, 24)

        // 2. DrawingImage via DrawImage (scaled 2x into 64x64)
        var drawingImage = new DrawingImage(group);
        byte[] imgPx = RenderToBytes(64, 64, dc => dc.DrawImage(drawingImage, new Rect(0, 0, 64, 64)));
        Assert.Equal(255, imgPx[(((16 * 64) + 16) * 4) + 1]);  // Lime in top-left quadrant
        Assert.Equal(255, imgPx[(((48 * 64) + 48) * 4)]);      // Blue in bottom-right quadrant

        // 3. DrawingBrush filling 64x64
        var brush = new DrawingBrush(group);
        byte[] brushPx = RenderToBytes(64, 64, dc => dc.DrawRectangle(brush, null, new Rect(0, 0, 64, 64)));
        Assert.Equal(255, brushPx[(((16 * 64) + 16) * 4) + 1]);
        Assert.Equal(255, brushPx[(((48 * 64) + 48) * 4)]);
    }

    [Fact]
    public void VisualClip_EllipseGeometry_MasksCornersAndKeepsCenter()
    {
        var visual = new DrawingVisual
        {
            Clip = new EllipseGeometry(new Point(32, 32), 24, 24)
        };
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 64, 64));
        }

        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        byte[] px = new byte[64 * 64 * 4];
        rtb.CopyPixels(px, 64 * 4, 0);

        Assert.Equal(255, px[(((32 * 64) + 32) * 4) + 2]); // center is red
        Assert.Equal(0, px[(((4 * 64) + 4) * 4) + 3]);     // corner outside ellipse is transparent
    }

    [Fact]
    public void VisualOpacityMask_DrawingBrush_MasksAlpha()
    {
        // Mask has opaque white on left half (0..32) and transparent on right half (32..64).
        var maskDrawing = new DrawingGroup();
        maskDrawing.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 32, 64))));
        maskDrawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(32, 0, 32, 64))));

        var visual = new DrawingVisual
        {
            OpacityMask = new DrawingBrush(maskDrawing)
        };
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 64, 64));
        }

        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        byte[] px = new byte[64 * 64 * 4];
        rtb.CopyPixels(px, 64 * 4, 0);

        Assert.Equal(255, px[(((32 * 64) + 12) * 4) + 2]); // left half visible red
        Assert.Equal(0, px[(((32 * 64) + 52) * 4) + 3]);   // right half masked out
    }

    [Fact]
    public void BrushTransforms_ImageBrushAndRadialGradientScale_AreApplied()
    {
        // 2x2 solid red bitmap painted into 64x64 with ImageBrush translated right by +32px.
        byte[] red2x2 = [0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255];
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, red2x2, 8);
        var imgBrush = new ImageBrush(bmp)
        {
            Transform = new TranslateTransform(32, 0)
        };
        byte[] px = RenderToBytes(64, 32, dc => dc.DrawRectangle(imgBrush, null, new Rect(0, 0, 64, 32)));
        Assert.Equal(0, px[(((16 * 64) + 8) * 4) + 3]);     // left half empty after +32 X shift
        Assert.Equal(255, px[(((16 * 64) + 48) * 4) + 2]);  // right half red

        // RadialGradientBrush with RadiusX/Y=0.1 scaled 4x via Transform -> covers far beyond 0.1.
        var radBrush = new RadialGradientBrush(Colors.Red, Colors.Blue)
        {
            Center = new Point(0, 0),
            GradientOrigin = new Point(0, 0),
            RadiusX = 0.1,
            RadiusY = 0.1,
            Transform = new ScaleTransform(4, 4)
        };
        byte[] radPx = RenderToBytes(64, 64, dc => dc.DrawRectangle(radBrush, null, new Rect(0, 0, 64, 64)));
        // At (10, 0): unscaled radius=6.4 would already be pure blue (t>1); 4x scaled radius=25.6 blends red (>100).
        int probeIdx = 10 * 4;
        Assert.True(radPx[probeIdx + 2] > 100, $"expected scaled radial gradient to retain red at x=10, got R={radPx[probeIdx + 2]}");
    }

    [Fact]
    public void GeometryHitTest_ExactFillAndStrokeContains_WorksOnLinux()
    {
        var circle = new EllipseGeometry(new Point(50, 50), 30, 30);
        Assert.True(circle.FillContains(new Point(50, 50)));
        // Corner (22, 22) is inside circle's bounding box [20..80] but OUTSIDE the circle!
        Assert.False(circle.FillContains(new Point(22, 22)));

        // Large ellipse: (740, 740) is inside the cubic Bezier control polygon (~776,776)
        // but outside the true circle (r = 1000, diagonal = 707.1).
        var largeCircle = new EllipseGeometry(new Point(0, 0), 1000, 1000);
        Assert.False(largeCircle.FillContains(new Point(740, 740)));
        Assert.True(largeCircle.FillContains(new Point(700, 700)));

        // StrokeContains: on the circumference (80, 50) -> true; at center (50, 50) -> false.
        var pen = new Pen(Brushes.Black, 6);
        Assert.True(circle.StrokeContains(pen, new Point(80, 50)));
        Assert.False(circle.StrokeContains(pen, new Point(50, 50)));
        Assert.False(circle.StrokeContains(pen, new Point(95, 50)));

        // LineGeometry stroke hit-test.
        var line = new LineGeometry(new Point(10, 10), new Point(90, 10));
        Assert.True(line.StrokeContains(pen, new Point(50, 11)));
        Assert.False(line.StrokeContains(pen, new Point(50, 25)));
    }
}
