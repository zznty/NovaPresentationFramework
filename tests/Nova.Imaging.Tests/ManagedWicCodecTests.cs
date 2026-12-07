using System.IO;
using System.Runtime.InteropServices;

namespace Nova.Imaging.Tests;

public sealed class ManagedWicCodecTests
{
    [Fact]
    public unsafe void CreateBitmapFromMemory_Bgr24AndGray8_ReadsAccurateBytes()
    {
        // 2x1 Bgr24: pixel 0 = red (B=0,G=0,R=255), pixel 1 = blue (B=255,G=0,R=0)
        byte[] bgr24 = [0, 0, 255, 255, 0, 0];
        fixed (byte* ptr = bgr24)
        {
            Assert.Equal(0, ManagedWicCodec.CreateBitmapFromMemory(2, 1, WicPixelFormat.Bgr24, 6, bgr24.Length, (nint)ptr, out nint token));
            try
            {
                byte[] outRgba = new byte[8];
                fixed (byte* dst = outRgba)
                {
                    Assert.Equal(0, ManagedWicCodec.BitmapSourceCopyPixels(token, 0, 0, 2, 1, WicPixelFormat.Rgba32, 8, outRgba.Length, (nint)dst));
                }

                Assert.Equal([255, 0, 0, 255, 0, 0, 255, 255], outRgba);
            }
            finally
            {
                WicHandleTable.Release(token);
            }
        }

        // 2x1 Gray8: pixel 0 = 40, pixel 1 = 200
        byte[] gray8 = [40, 200];
        fixed (byte* ptr = gray8)
        {
            Assert.Equal(0, ManagedWicCodec.CreateBitmapFromMemory(2, 1, WicPixelFormat.Gray8, 2, gray8.Length, (nint)ptr, out nint token));
            try
            {
                byte[] outGray = new byte[2];
                fixed (byte* dst = outGray)
                {
                    Assert.Equal(0, ManagedWicCodec.BitmapSourceCopyPixels(token, 0, 0, 2, 1, WicPixelFormat.Gray8, 2, outGray.Length, (nint)dst));
                }

                Assert.Equal([40, 200], outGray);
            }
            finally
            {
                WicHandleTable.Release(token);
            }
        }
    }

    [Fact]
    public unsafe void ClipperScalerRotator_AndEncoders_RoundTripPixels()
    {
        // 4x2 BGRA image: top-left 2x2 red, top-right 2x2 blue.
        byte[] pixels = new byte[4 * 2 * 4];
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int o = ((y * 4) + x) * 4;
                bool right = x >= 2;
                pixels[o] = right ? (byte)255 : (byte)0;     // B
                pixels[o + 1] = 0;                           // G
                pixels[o + 2] = right ? (byte)0 : (byte)255; // R
                pixels[o + 3] = 255;                         // A
            }
        }

        fixed (byte* ptr = pixels)
        {
            Assert.Equal(0, ManagedWicCodec.CreateBitmapFromMemory(4, 2, WicPixelFormat.Bgra32, 16, pixels.Length, (nint)ptr, out nint src));
            try
            {
                // Clip right half (2x2 blue).
                Assert.Equal(0, ManagedWicCodec.CreateTransformSlot(out nint clipper));
                Assert.Equal(0, ManagedWicCodec.BitmapClipperInitialize(clipper, src, 2, 0, 2, 2));
                Assert.Equal(0, ManagedWicCodec.BitmapSourceGetSize(clipper, out int cw, out int ch));
                Assert.Equal((2, 2), (cw, ch));

                // Scale 2x2 -> 4x4.
                Assert.Equal(0, ManagedWicCodec.CreateTransformSlot(out nint scaler));
                Assert.Equal(0, ManagedWicCodec.BitmapScalerInitialize(scaler, clipper, 4, 4));
                Assert.Equal(0, ManagedWicCodec.BitmapSourceGetSize(scaler, out int sw, out int sh));
                Assert.Equal((4, 4), (sw, sh));

                // Rotate90: 4x2 -> 2x4.
                Assert.Equal(0, ManagedWicCodec.CreateTransformSlot(out nint rotator));
                Assert.Equal(0, ManagedWicCodec.BitmapFlipRotatorInitialize(rotator, src, 1));
                Assert.Equal(0, ManagedWicCodec.BitmapSourceGetSize(rotator, out int rw, out int rh));
                Assert.Equal((2, 4), (rw, rh));

                // Encode PNG + WebP + GIF and decode back.
                foreach (WicContainerFormat fmt in new[] { WicContainerFormat.Png, WicContainerFormat.Bmp, WicContainerFormat.Webp, WicContainerFormat.Gif })
                {
                    using MemoryStream ms = new();
                    Assert.Equal(0, ManagedWicCodec.EncodeFrames(ms, fmt, [scaler]));
                    ms.Position = 0;
                    Assert.Equal(0, ManagedWicCodec.CreateDecoder(ms, out nint dec, out WicContainerFormat detected));
                    Assert.Equal(fmt, detected);
                    WicHandleTable.Release(dec);
                }

                WicHandleTable.Release(rotator);
                WicHandleTable.Release(scaler);
                WicHandleTable.Release(clipper);
            }
            finally
            {
                WicHandleTable.Release(src);
            }
        }
    }

    [Fact]
    public unsafe void DoubleBufferedBitmap_LockWriteUnlock_SyncsPixels()
    {
        Assert.Equal(0, ManagedWicCodec.CreateDoubleBufferedBitmap(2, 2, 96, 96, WicPixelFormat.Bgra32, out nint db));
        try
        {
            Assert.Equal(0, ManagedWicCodec.DoubleBufferedBitmapGetBackBuffer(db, out nint bb, out uint size));
            Assert.Equal(16u, size);
            try
            {
                Assert.Equal(0, ManagedWicCodec.BitmapLock(bb, 0, 0, 2, 2, out nint lk));
                Assert.Equal(0, ManagedWicCodec.BitmapLockGetStride(lk, out uint stride));
                Assert.Equal(8u, stride);
                Assert.Equal(0, ManagedWicCodec.BitmapLockGetDataPointer(lk, out uint lockSize, out nint ptr));
                Assert.Equal(16u, lockSize);
                // Write green pixel at (0,0) in BGRA.
                byte* p = (byte*)ptr;
                p[0] = 0; p[1] = 255; p[2] = 0; p[3] = 255;
                // Releasing the lock syncs backbuffer into Image<Bgra32>.
                WicHandleTable.Release(lk);

                byte[] readback = new byte[16];
                fixed (byte* dst = readback)
                {
                    Assert.Equal(0, ManagedWicCodec.BitmapSourceCopyPixels(bb, 0, 0, 2, 2, WicPixelFormat.Bgra32, 8, 16, (nint)dst));
                }

                Assert.Equal([0, 255, 0, 255], readback[..4]);
            }
            finally
            {
                WicHandleTable.Release(bb);
            }
        }
        finally
        {
            WicHandleTable.Release(db);
        }
    }

    [Fact]
    public unsafe void ProgressiveDecoder_MultipleGetFrameAndReleaseThenUpdate_DoesNotThrowOrUseAfterFree()
    {
        Assert.Equal(0, ManagedWicCodec.CreateProgressiveDecoderToken(WicContainerFormat.Png, out nint decToken));
        try
        {
            ManagedWicDecoder activeDecoder = Assert.IsType<ManagedWicDecoder>(WicHandleTable.TryGet<ManagedWicDecoder>(decToken));

            SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Bgra32>? img1 = new(2, 2);
            try
            {
                img1[0, 0] = new SixLabors.ImageSharp.PixelFormats.Bgra32(10, 20, 30, 255);
                activeDecoder.UpdateFrame(img1);
                img1 = null;
            }
            finally
            {
                img1?.Dispose();
            }

            Assert.Equal(0, ManagedWicCodec.GetFrame(decToken, 0, out nint frame1));
            Assert.Equal(0, ManagedWicCodec.GetFrame(decToken, 0, out nint frame2));
            Assert.Equal(frame1, frame2);

            // Release one reference: the second must remain alive and readable.
            WicHandleTable.Release(frame1);
            byte[] buf = new byte[16];
            fixed (byte* dst = buf)
            {
                Assert.Equal(0, ManagedWicCodec.BitmapSourceCopyPixels(frame2, 0, 0, 2, 2, WicPixelFormat.Bgra32, 8, 16, (nint)dst));
            }

            Assert.Equal([30, 20, 10, 255], buf[..4]);

            // Release last reference, then push a new progressive frame: must not throw ObjectDisposedException.
            WicHandleTable.Release(frame2);
            SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Bgra32>? img2 = new(2, 2);
            try
            {
                img2[0, 0] = new SixLabors.ImageSharp.PixelFormats.Bgra32(40, 50, 60, 255);
                activeDecoder.UpdateFrame(img2);
                img2 = null;
            }
            finally
            {
                img2?.Dispose();
            }

            Assert.Equal(0, ManagedWicCodec.GetFrame(decToken, 0, out nint frame3));
            fixed (byte* dst = buf)
            {
                Assert.Equal(0, ManagedWicCodec.BitmapSourceCopyPixels(frame3, 0, 0, 2, 2, WicPixelFormat.Bgra32, 8, 16, (nint)dst));
            }

            Assert.Equal([60, 50, 40, 255], buf[..4]);
            WicHandleTable.Release(frame3);
        }
        finally
        {
            WicHandleTable.Release(decToken);
        }
    }

    [Fact]
    public unsafe void ClipperAndLock_IntegerOverflowCoords_ReturnInvalidArgInsteadOfThrowing()
    {
        byte[] px = new byte[4 * 4 * 4];
        fixed (byte* p = px)
        {
            Assert.Equal(0, ManagedWicCodec.CreateBitmapFromMemory(4, 4, WicPixelFormat.Bgra32, 16, 64, (nint)p, out nint bmp));
            Assert.Equal(0, ManagedWicCodec.CreateTransformSlot(out nint clipper));
            try
            {
                Assert.Equal(unchecked((int)0x80070057), ManagedWicCodec.BitmapClipperInitialize(clipper, bmp, int.MaxValue, 0, 2, 2));
                Assert.Equal(unchecked((int)0x80070057), ManagedWicCodec.BitmapLock(bmp, int.MaxValue, 0, 2, 2, out nint lk));
                Assert.Equal(0, lk);
            }
            finally
            {
                WicHandleTable.Release(clipper);
                WicHandleTable.Release(bmp);
            }
        }
    }
}
