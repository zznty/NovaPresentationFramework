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
}
