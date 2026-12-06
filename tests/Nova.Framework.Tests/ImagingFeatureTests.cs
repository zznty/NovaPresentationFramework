using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nova.SdlSource;

namespace Nova.Framework.Tests;

public sealed partial class WindowTextBlockTests
{
    [Fact]
    public void CroppedBitmap_AndTransformedBitmap_WorkEndToEndOnLinux()
    {
        // 4x2 BGRA: left 2x2 red, right 2x2 blue.
        byte[] bgra = new byte[4 * 2 * 4];
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int o = ((y * 4) + x) * 4;
                bool right = x >= 2;
                bgra[o] = right ? (byte)255 : (byte)0;
                bgra[o + 1] = 0;
                bgra[o + 2] = right ? (byte)0 : (byte)255;
                bgra[o + 3] = 255;
            }
        }

        BitmapSource source = BitmapSource.Create(4, 2, 96, 96, PixelFormats.Bgra32, null, bgra, 16);

        var cropped = new CroppedBitmap(source, new Int32Rect(2, 0, 2, 2));
        Assert.Equal(2, cropped.PixelWidth);
        Assert.Equal(2, cropped.PixelHeight);
        byte[] croppedPx = new byte[2 * 2 * 4];
        cropped.CopyPixels(croppedPx, 8, 0);
        Assert.Equal(255, croppedPx[0]); // B
        Assert.Equal(0, croppedPx[2]);   // R

        var scaled = new TransformedBitmap(cropped, new ScaleTransform(2, 3));
        Assert.Equal(4, scaled.PixelWidth);
        Assert.Equal(6, scaled.PixelHeight);

        var rotated = new TransformedBitmap(source, new RotateTransform(90));
        Assert.Equal(2, rotated.PixelWidth);
        Assert.Equal(4, rotated.PixelHeight);
    }

    [Fact]
    public void BitmapEncoders_SaveAndDecodeBack_OnLinux()
    {
        byte[] bgra = [0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255]; // 2x2 green
        BitmapSource src = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, bgra, 8);

        BitmapEncoder[] encoders =
        [
            new PngBitmapEncoder(),
            new BmpBitmapEncoder(),
            new JpegBitmapEncoder { QualityLevel = 95 },
            new GifBitmapEncoder(),
            new TiffBitmapEncoder()
        ];

        foreach (BitmapEncoder encoder in encoders)
        {
            encoder.Frames.Add(BitmapFrame.Create(src));
            using MemoryStream ms = new();
            encoder.Save(ms);
            Assert.True(ms.Length > 0);

            ms.Position = 0;
            BitmapDecoder decoded = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Assert.Equal(2, decoded.Frames[0].PixelWidth);
            Assert.Equal(2, decoded.Frames[0].PixelHeight);
        }
    }

    [Fact]
    public void WriteableBitmap_WritePixels_CopyPixels_AndRendersInWindow()
    {
        var wb = new WriteableBitmap(32, 32, 96, 96, PixelFormats.Bgra32, null);
        byte[] red = new byte[32 * 32 * 4];
        for (int i = 0; i < red.Length; i += 4)
        {
            red[i] = 0;
            red[i + 1] = 0;
            red[i + 2] = 255;
            red[i + 3] = 255;
        }

        wb.WritePixels(new Int32Rect(0, 0, 32, 32), red, 32 * 4, 0);

        byte[] readback = new byte[4];
        wb.CopyPixels(new Int32Rect(4, 4, 1, 1), readback, 4, 0);
        Assert.Equal([0, 0, 255, 255], readback);

        var window = new Window
        {
            Width = 64,
            Height = 64,
            Background = Brushes.Black,
            Content = new Image { Source = wb, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top }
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
            ReadOnlySpan<byte> frame = source.ReadbackRgba().Span;
            int idx = ((16 * source.PixelWidth) + 16) * 4;
            Assert.True(frame[idx] > 200 && frame[idx + 1] < 30 && frame[idx + 2] < 30,
                $"expected red WriteableBitmap pixel at (16,16), got ({frame[idx]},{frame[idx + 1]},{frame[idx + 2]},{frame[idx + 3]})");
        }
        finally
        {
            window.Close();
        }
    }
}
