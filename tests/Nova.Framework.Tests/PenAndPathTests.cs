using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nova.Framework.Tests;

public sealed partial class WindowTextBlockTests
{
    [Fact]
    public void PathGeometry_MultiFigureFillRule_EvenOddLeavesHoleAndNonzeroFillsCenter()
    {
        static PathGeometry MakeConcentricSquares(FillRule rule)
        {
            var outer = new PathFigure(new Point(4, 4),
                [new LineSegment(new Point(60, 4), true), new LineSegment(new Point(60, 60), true), new LineSegment(new Point(4, 60), true)],
                closed: true);
            var inner = new PathFigure(new Point(20, 20),
                [new LineSegment(new Point(44, 20), true), new LineSegment(new Point(44, 44), true), new LineSegment(new Point(20, 44), true)],
                closed: true);
            return new PathGeometry([outer, inner], rule, null);
        }

        // EvenOdd: outer ring filled red, inner square (32, 32) hollow/transparent.
        byte[] evenOddPx = RenderToBytes(64, 64, dc =>
            dc.DrawGeometry(Brushes.Red, null, MakeConcentricSquares(FillRule.EvenOdd)));
        Assert.Equal(255, evenOddPx[(((10 * 64) + 10) * 4) + 2]); // R=255 in ring
        Assert.Equal(0, evenOddPx[(((32 * 64) + 32) * 4) + 3]);   // A=0 in hole

        // Nonzero (same winding for both figures): center (32, 32) is FILLED red.
        byte[] nonZeroPx = RenderToBytes(64, 64, dc =>
            dc.DrawGeometry(Brushes.Red, null, MakeConcentricSquares(FillRule.Nonzero)));
        Assert.Equal(255, nonZeroPx[(((32 * 64) + 32) * 4) + 2]);
        Assert.Equal(255, nonZeroPx[(((32 * 64) + 32) * 4) + 3]);
    }

    [Fact]
    public void Pen_DashStyle_Caps_AndGradientBrush_RenderAccurately()
    {
        // Dashed horizontal line: thickness=4, DashStyle [2, 2] -> 8px on, 8px off from x=8..56 at y=16.
        var dashedPen = new Pen(Brushes.Red, 4)
        {
            DashStyle = new DashStyle([2, 2], 0)
        };
        byte[] dashPx = RenderToBytes(64, 32, dc =>
            dc.DrawLine(dashedPen, new Point(8, 16), new Point(56, 16)));
        Assert.Equal(255, dashPx[(((16 * 64) + 12) * 4) + 3]); // inside first dash [8..16]
        Assert.Equal(0, dashPx[(((16 * 64) + 20) * 4) + 3]);   // inside first gap [16..24]
        Assert.Equal(255, dashPx[(((16 * 64) + 28) * 4) + 3]); // inside second dash [24..32]

        // Round cap extends half thickness (6px) past endpoint x=48 -> x=52 is inked; Flat cap is transparent at x=52.
        var roundPen = new Pen(Brushes.Lime, 12) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var flatPen = new Pen(Brushes.Lime, 12) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        byte[] roundPx = RenderToBytes(64, 32, dc => dc.DrawLine(roundPen, new Point(16, 16), new Point(48, 16)));
        byte[] flatPx = RenderToBytes(64, 32, dc => dc.DrawLine(flatPen, new Point(16, 16), new Point(48, 16)));
        Assert.Equal(255, roundPx[(((16 * 64) + 52) * 4) + 3]);
        Assert.Equal(0, flatPx[(((16 * 64) + 52) * 4) + 3]);

        // Gradient pen (Red -> Blue horizontally): left end red, right end blue.
        var gradBrush = new LinearGradientBrush(Colors.Red, Colors.Blue, new Point(0, 0.5), new Point(1, 0.5));
        var gradPen = new Pen(gradBrush, 8);
        byte[] gradPx = RenderToBytes(64, 32, dc => dc.DrawLine(gradPen, new Point(4, 16), new Point(60, 16)));
        int leftIdx = ((16 * 64) + 8) * 4;
        int rightIdx = ((16 * 64) + 56) * 4;
        Assert.True(gradPx[leftIdx + 2] > 180 && gradPx[leftIdx] < 80, "left end of gradient pen should be red");
        Assert.True(gradPx[rightIdx] > 180 && gradPx[rightIdx + 2] < 80, "right end of gradient pen should be blue");
    }

    private static byte[] RenderToBytes(int width, int height, Action<DrawingContext> draw)
    {
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            draw(dc);
        }

        rtb.Render(visual);
        byte[] buffer = new byte[width * height * 4];
        rtb.CopyPixels(buffer, width * 4, 0);
        return buffer;
    }
}
