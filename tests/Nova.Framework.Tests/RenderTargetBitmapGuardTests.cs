using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nova.SdlSource;

namespace Nova.Framework.Tests;

public sealed partial class WindowTextBlockTests
{
    [Fact]
    public void RenderTargetBitmap_RenderClearClone_ProducesExpectedPixels()
    {
        var rtb = new RenderTargetBitmap(64, 48, 96, 96, PixelFormats.Pbgra32);

        var redVisual = new DrawingVisual();
        using (DrawingContext dc = redVisual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 32, 32));
        }

        rtb.Render(redVisual);

        byte[] buffer = new byte[64 * 48 * 4];
        rtb.CopyPixels(buffer, 64 * 4, 0);

        // (16, 16) inside red rect: Pbgra32 -> B=0, G=0, R=255, A=255.
        int redOffset = ((16 * 64) + 16) * 4;
        Assert.Equal(0, buffer[redOffset]);
        Assert.Equal(0, buffer[redOffset + 1]);
        Assert.Equal(255, buffer[redOffset + 2]);
        Assert.Equal(255, buffer[redOffset + 3]);

        // (48, 40) outside: transparent black.
        int emptyOffset = ((40 * 64) + 48) * 4;
        Assert.Equal(0, buffer[emptyOffset + 3]);

        // Second Render accumulates over existing pixels without erasing the first.
        var blueVisual = new DrawingVisual();
        using (DrawingContext dc = blueVisual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Blue, null, new Rect(32, 0, 32, 32));
        }

        rtb.Render(blueVisual);
        rtb.CopyPixels(buffer, 64 * 4, 0);
        Assert.Equal(255, buffer[redOffset + 2]); // still red at (16, 16)
        int blueOffset = ((16 * 64) + 48) * 4;
        Assert.Equal(255, buffer[blueOffset]);     // B=255 at (48, 16)
        Assert.Equal(255, buffer[blueOffset + 3]); // A=255

        // Clone preserves the rendered pixels independently of Clear().
        RenderTargetBitmap clone = (RenderTargetBitmap)rtb.Clone();
        rtb.Clear();
        rtb.CopyPixels(buffer, 64 * 4, 0);
        Assert.Equal(0, buffer[redOffset + 3]);
        Assert.Equal(0, buffer[blueOffset + 3]);

        byte[] cloneBuffer = new byte[64 * 48 * 4];
        clone.CopyPixels(cloneBuffer, 64 * 4, 0);
        Assert.Equal(255, cloneBuffer[redOffset + 2]);
        Assert.Equal(255, cloneBuffer[blueOffset]);
    }

    [Fact]
    public void RenderTargetBitmap_UsedAsImageSourceAndNonBitmapWindowIcon_RendersCleanly()
    {
        var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Lime, null, new Rect(0, 0, 32, 32));
        }

        rtb.Render(visual);

        // Non-BitmapSource Window.Icon (DrawingImage) uses RenderTargetBitmap internally on Linux (0037).
        var iconDrawing = new GeometryDrawing(Brushes.Orange, null, new RectangleGeometry(new Rect(0, 0, 16, 16)));
        var window = new Window
        {
            Width = 64,
            Height = 64,
            Background = Brushes.Black,
            Icon = new DrawingImage(iconDrawing),
            Content = new Image
            {
                Source = rtb,
                Width = 32,
                Height = 32,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            }
        };
        window.Show();
        try
        {
            var source = Assert.IsType<SdlPresentationSource>(PresentationSource.FromVisual(window));
            source.EnableReadback();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                () => { },
                System.Windows.Threading.DispatcherPriority.Render);
            source.Present();
            ReadOnlySpan<byte> pixels = source.ReadbackRgba().Span;
            int idx = ((16 * source.PixelWidth) + 16) * 4;
            Assert.True(pixels[idx] < 30 && pixels[idx + 1] > 200 && pixels[idx + 2] < 30,
                $"expected lime RenderTargetBitmap pixel at (16,16), got ({pixels[idx]},{pixels[idx + 1]},{pixels[idx + 2]},{pixels[idx + 3]})");
        }
        finally
        {
            window.Close();
        }
    }
}
