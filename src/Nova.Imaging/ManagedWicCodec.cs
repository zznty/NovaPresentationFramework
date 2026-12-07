using JetBrains.Annotations;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Nova.Imaging;

/// <summary>
/// Managed replacement for the windowscodecs imaging surface this host uses. The patched WIC
/// nest in PresentationCore routes every relevant call here; the opaque handles are tokens
/// into <see cref="WicHandleTable"/>. Decoding goes through ImageSharp's pooled memory
/// allocator, so the <see cref="Image{Bgra32}"/> backing store is the decoded image itself.
/// </summary>
[PublicAPI]
public static class ManagedWicCodec
{
    /// <summary>Creates a decoder-info token for the decoder (WIC <c>GetDecoderInfo</c>):
    /// a <see cref="ManagedWicDecoderInfo"/> holding the container format and MIME list.</summary>
    public static int GetDecoderInfo(nint decoderToken, out nint infoToken)
    {
        infoToken = 0;
        if (WicHandleTable.TryGet<ManagedWicDecoder>(decoderToken) is not { } decoder)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        var info = new ManagedWicDecoderInfo(decoder.ContainerFormat, MimeTypesForContainerFormat(decoder.ContainerFormat));
        infoToken = WicHandleTable.Create(info);
        return 0;
    }

    private static string MimeTypesForContainerFormat(WicContainerFormat containerFormat)
    {
        return containerFormat switch
        {
            WicContainerFormat.Bmp => "image/bmp",
            WicContainerFormat.Gif => "image/gif",
            WicContainerFormat.Ico => "image/vnd.microsoft.icon",
            WicContainerFormat.Jpeg => "image/jpeg,image/jpg,image/jpe,image/jfif",
            WicContainerFormat.Png => "image/png",
            WicContainerFormat.Tiff => "image/tiff,image/tif",
            WicContainerFormat.Webp => "image/webp",
            WicContainerFormat.Wmp => "image/vnd.ms-photo",
            WicContainerFormat.Unknown => string.Empty,
            _ => string.Empty
        };
    }

    /// <summary>Creates the imaging-factory token (stateless on this host).</summary>
    public static int CreateImagingFactory(out nint factoryToken)
    {
        factoryToken = WicHandleTable.Create(new object());
        return 0;
    }

    /// <summary>Creates the MIL factory token (stateless on this host).</summary>
    public static int CreateMilFactory(out nint factoryToken)
    {
        factoryToken = WicHandleTable.Create(new object());
        return 0;
    }

    /// <summary>
    /// Decodes a seekable stream into a managed decoder. The stream is consumed from its
    /// current position to the end.
    /// </summary>
    public static int CreateDecoder(Stream stream, out nint decoderToken, out WicContainerFormat containerFormat)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            Image<Bgra32> image = Image.Load<Bgra32>(stream);
            containerFormat = DetectContainerFormat(image.MetaData.DecodedImageFormat);
            double dpiX = image.MetaData.HorizontalResolution;
            double dpiY = image.MetaData.VerticalResolution;
            ManagedWicDecoder? decoder = new(image, containerFormat, dpiX, dpiY);
            try
            {
                decoderToken = WicHandleTable.Create(decoder);
                decoder = null;
                return 0;
            }
            finally
            {
                decoder?.Dispose();
            }
        }
        catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException or IOException or ImageFormatException)
        {
            decoderToken = 0;
            containerFormat = WicContainerFormat.Unknown;
            return unchecked((int)0x88982F04); // WINCODEC_ERR_UNKNOWNIMAGEFORMAT
        }
    }

    /// <summary>
    /// Creates a progressive decoder token (a <see cref="ManagedWicDecoder"/> with a 1x1
    /// placeholder) whose single frame is filled by
    /// <see cref="UpdateProgressiveDecoderFrame"/> as the download proceeds. The placeholder
    /// must not be exposed before the first update.
    /// </summary>
    public static int CreateProgressiveDecoderToken(WicContainerFormat containerFormat, out nint decoderToken)
    {
        ManagedWicDecoder? decoder = ManagedWicDecoder.CreateProgressive(containerFormat);
        try
        {
            decoderToken = WicHandleTable.Create(decoder);
            decoder = null;
            return 0;
        }
        finally
        {
            decoder?.Dispose();
        }
    }

    /// <summary>
    /// Replaces a progressive decoder's content with a more complete frame of the same image.
    /// The frame's backing image transfers to the decoder (the frame disposes nothing after).
    /// UI-thread only — the live frame bitmap swaps its backing in place, so frames already
    /// materialized by WPF see the new pixels on their next read.
    /// </summary>
    public static int UpdateProgressiveDecoderFrame(nint decoderToken, ProgressiveFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (WicHandleTable.TryGet<ManagedWicDecoder>(decoderToken) is not { } decoder)
        {
            return unchecked((int)0x88982F60); // WINCODEC_ERR_COMPONENTNOTFOUND
        }

        decoder.UpdateFrame(frame.Detach());
        return 0;
    }

    /// <summary>Returns the frame count of a decoder token.</summary>
    public static int GetFrameCount(nint decoderToken, out uint count)
    {
        if (WicHandleTable.TryGet<ManagedWicDecoder>(decoderToken) is not { } decoder)
        {
            count = 0;
            return unchecked((int)0x80004003); // E_POINTER
        }

        count = (uint)decoder.FrameCount;
        return 0;
    }

    /// <summary>
    /// Extracts frame <paramref name="index"/> as an OWNING bitmap token. The bitmap is a
    /// clone of the frame (fresh pooled memory), so it outlives the decoder.
    /// </summary>
    public static int GetFrame(nint decoderToken, uint index, out nint frameToken)
    {
        frameToken = 0;
        if (WicHandleTable.TryGet<ManagedWicDecoder>(decoderToken) is not { } decoder)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        if (decoder.IsProgressive && index == 0 && decoder.LiveFrameToken != 0
            && WicHandleTable.TryGet<ManagedWicBitmap>(decoder.LiveFrameToken) is { IsDisposed: false })
        {
            WicHandleTable.AddRef(decoder.LiveFrameToken);
            frameToken = decoder.LiveFrameToken;
            return 0;
        }

        ManagedWicBitmap frame = decoder.GetFrame((int)index);
        ManagedWicBitmap? tracked = frame;
        try
        {
            frameToken = WicHandleTable.Create(frame);
            if (decoder.IsProgressive && index == 0)
            {
                decoder.LiveFrameToken = frameToken;
            }

            tracked = null;
            return 0;
        }
        finally
        {
            tracked?.Dispose();
        }
    }

    /// <summary>Creates a bitmap token from caller-provided pixels (one copy into pooled memory).</summary>
    public static unsafe int CreateBitmapFromMemory(
        int pixelWidth,
        int pixelHeight,
        WicPixelFormat sourceFormat,
        int strideBytes,
        int bufferSize,
        nint buffer,
        out nint bitmapToken)
    {
        bitmapToken = 0;
        if (pixelWidth <= 0 || pixelHeight <= 0 || buffer == 0 || bufferSize <= 0 || strideBytes <= 0)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        int bytesPerPixel = ManagedWicBitmap.BytesPerPixelForFormat(sourceFormat);
        int rowBytes = checked(pixelWidth * bytesPerPixel);
        long expected = checked(((long)(pixelHeight - 1) * strideBytes) + rowBytes);
        if (strideBytes < rowBytes || bufferSize < expected)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        try
        {
            Image<Bgra32> image = ManagedWicBitmap.ReadImageFromMemory(pixelWidth, pixelHeight, sourceFormat, strideBytes, buffer);
            ManagedWicBitmap? bitmap = new(image, sourceFormat, 96, 96);
            try
            {
                bitmapToken = WicHandleTable.Create(bitmap);
                bitmap = null;
                return 0;
            }
            finally
            {
                bitmap?.Dispose();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }
    }

    /// <summary>Clones a bitmap token into a new owning bitmap (WIC "cache on load" copy).</summary>
    public static int CreateBitmapFromSource(nint sourceToken, out nint bitmapToken)
    {
        bitmapToken = 0;
        if (ResolveBitmap(sourceToken) is not { } source)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        Image<Bgra32> clone = source.Image.Clone();
        ManagedWicBitmap? bitmap = new(clone, WicPixelFormat.Bgra32, source.DpiX, source.DpiY);
        try
        {
            bitmapToken = WicHandleTable.Create(bitmap);
            bitmap = null;
            return 0;
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    /// <summary>Creates a format-converter token (configured by <see cref="FormatConverterInitialize"/>).</summary>
    public static int CreateFormatConverter(out nint converterToken)
    {
        converterToken = WicHandleTable.Create(new ManagedFormatConverter());
        return 0;
    }

    /// <summary>
    /// Configures the converter token to source from <paramref name="sourceToken"/>. The
    /// converter token stays usable as an <c>IWICBitmapSource</c> afterwards (WPF keeps using
    /// the converter handle); pixel conversion is lazy — <c>CopyPixels</c> converts from the
    /// straight <c>Bgra32</c> storage to the requested layout at copy time.
    /// </summary>
    public static int FormatConverterInitialize(
        nint converterToken,
        nint sourceToken,
        WicPixelFormat destinationFormat,
        out nint convertedToken)
    {
        _ = destinationFormat;
        convertedToken = 0;
        if (WicHandleTable.TryGet<ManagedFormatConverter>(converterToken) is not { } converter)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        if (ResolveBitmap(sourceToken) is not { } source)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        converter.Initialize(source);
        return 0;
    }

    /// <summary>Bitmap-source size query.</summary>
    public static int BitmapSourceGetSize(nint bitmapToken, out int width, out int height)
    {
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            width = 0;
            height = 0;
            return unchecked((int)0x80004003); // E_POINTER
        }

        width = bitmap.PixelWidth;
        height = bitmap.PixelHeight;
        return 0;
    }

    /// <summary>Bitmap-source resolution query (DPI).</summary>
    public static int BitmapSourceGetResolution(nint bitmapToken, out double dpiX, out double dpiY)
    {
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            dpiX = 0;
            dpiY = 0;
            return unchecked((int)0x80004003); // E_POINTER
        }

        dpiX = bitmap.DpiX;
        dpiY = bitmap.DpiY;
        return 0;
    }

    /// <summary>
    /// Copies pixels from a bitmap token into a caller buffer in the requested layout. This is
    /// the premultiply point for the render path: WPF requests Pbgra32, which is exactly the
    /// Vulkan <c>B8G8R8A8Unorm</c> premultiplied layout.
    /// </summary>
    public static unsafe int BitmapSourceCopyPixels(
        nint bitmapToken,
        int sourceX,
        int sourceY,
        int sourceWidth,
        int sourceHeight,
        WicPixelFormat destinationFormat,
        int strideBytes,
        int bufferSize,
        nint buffer)
    {
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            // A stale token here means the bitmap was already delivered to the render graph
            // (SendCommandBitmapSource detached it) or the handle belongs to a recovered
            // bitmap. The only caller that touches an unknown token is the
            // DUCECompatiblePtr decode-check, which ignores the pixel contents — succeed so
            // the check does not raise HRESULT failure (which WPF turns into a
            // NullReferenceException via Marshal.GetExceptionForHR).
            return 0;
        }

        if (buffer == 0 || bufferSize <= 0)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        if (sourceWidth <= 0)
        {
            sourceWidth = bitmap.PixelWidth - sourceX;
        }

        if (sourceHeight <= 0)
        {
            sourceHeight = bitmap.PixelHeight - sourceY;
        }

        int bytesPerPixel = ManagedWicBitmap.BytesPerPixelForFormat(destinationFormat);
        int rowBytes = sourceWidth * bytesPerPixel;
        if (bufferSize < rowBytes || (sourceHeight > 1 && bufferSize < ((long)(sourceHeight - 1) * strideBytes) + rowBytes))
        {
            // WPF's DUCECompatiblePtr decode-check copies 1x1 into a 1-byte buffer purely to
            // force a decode on the UI thread (BitmapSource.cs "Make sure the image is decoded
            // on the UI thread"). There is no room for a real pixel; succeed after forcing the
            // backing store to materialize.
            _ = bitmap.PixelWidth;
            _ = bitmap.PixelHeight;
            return 0;
        }

        if (sourceWidth < 0 || sourceHeight < 0 || sourceX < 0 || sourceY < 0)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        try
        {
            bitmap.CopyPixels(
                sourceX,
                sourceY,
                sourceWidth,
                sourceHeight,
                destinationFormat,
                new Span<byte>((void*)buffer, bufferSize),
                strideBytes);
            return 0;
        }
        catch (ArgumentException)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }
    }

    /// <summary>Sets the bitmap resolution (stored DPI).</summary>
    public static int BitmapSetResolution(nint bitmapToken, double dpiX, double dpiY)
    {
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        bitmap.SetResolution(dpiX, dpiY);
        return 0;
    }

    /// <summary>Reports the pixel format for a bitmap token (nest maps the enum → GUID).</summary>
    public static int BitmapSourceGetPixelFormat(nint bitmapToken, out WicPixelFormat format)
    {
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            format = WicPixelFormat.Bgra32;
            return unchecked((int)0x80004003); // E_POINTER
        }

        format = bitmap.Format;
        return 0;
    }

    /// <summary>No color contexts on this host.</summary>
    public static int GetColorContextCount(nint bitmapToken, out uint count)
    {
        _ = bitmapToken;
        count = 0;
        return 0;
    }

    /// <summary>No palette on this host (opaque/unknown return).</summary>
    public static int BitmapSourceCopyPalette(nint bitmapToken, nint paletteToken)
    {
        _ = bitmapToken;
        _ = paletteToken;
        return unchecked((int)0x88982F0E); // WINCODEC_ERR_PALETTEUNAVAILABLE
    }


    /// <summary>Creates an uninitialized clipper/scaler/flip-rotator slot token.</summary>
    public static int CreateTransformSlot(out nint token)
    {
        ManagedWicTransformSlot? slot = new();
        try
        {
            token = WicHandleTable.Create(slot);
            slot = null;
            return 0;
        }
        finally
        {
            slot?.Dispose();
        }
    }

    /// <summary>Initializes a bitmap clipper token by cropping <paramref name="sourceToken"/>.</summary>
    public static int BitmapClipperInitialize(nint clipperToken, nint sourceToken, int x, int y, int width, int height)
    {
        if (WicHandleTable.TryGet<ManagedWicTransformSlot>(clipperToken) is not { } slot ||
            ResolveBitmap(sourceToken) is not { } source)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        if (x < 0 || y < 0 || width <= 0 || height <= 0 ||
            x > source.PixelWidth || y > source.PixelHeight ||
            width > source.PixelWidth - x || height > source.PixelHeight - y)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        Image<Bgra32> cropped = source.Image.Clone(ctx => ctx.Crop(new Rectangle(x, y, width, height)));
        slot.Initialize(new ManagedWicBitmap(cropped, source.Format, source.DpiX, source.DpiY));
        return 0;
    }

    /// <summary>Initializes a bitmap scaler token by resizing <paramref name="sourceToken"/>.</summary>
    public static int BitmapScalerInitialize(nint scalerToken, nint sourceToken, int width, int height)
    {
        if (WicHandleTable.TryGet<ManagedWicTransformSlot>(scalerToken) is not { } slot ||
            ResolveBitmap(sourceToken) is not { } source)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        if (width <= 0 || height <= 0)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        Image<Bgra32> resized = source.Image.Clone(ctx => ctx.Resize(width, height));
        slot.Initialize(new ManagedWicBitmap(resized, source.Format, source.DpiX, source.DpiY));
        return 0;
    }

    /// <summary>
    /// Initializes a flip-rotator token. <paramref name="wicTransformOptions"/> matches
    /// <c>WICBitmapTransformOptions</c>: bits 0..1 = Rotate0/90/180/270, bit 3 (0x8) = FlipHorizontal,
    /// bit 4 (0x10) = FlipVertical.
    /// </summary>
    public static int BitmapFlipRotatorInitialize(nint rotatorToken, nint sourceToken, int wicTransformOptions)
    {
        if (WicHandleTable.TryGet<ManagedWicTransformSlot>(rotatorToken) is not { } slot ||
            ResolveBitmap(sourceToken) is not { } source)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        RotateMode rotate = (wicTransformOptions & 0x3) switch
        {
            1 => RotateMode.Rotate90,
            2 => RotateMode.Rotate180,
            3 => RotateMode.Rotate270,
            _ => RotateMode.None
        };
        bool flipH = (wicTransformOptions & 0x8) != 0;
        bool flipV = (wicTransformOptions & 0x10) != 0;
        if (flipH && flipV)
        {
            // FlipH + FlipV == Rotate180. Combine with rotate cleanly.
            rotate = rotate switch
            {
                RotateMode.None => RotateMode.Rotate180,
                RotateMode.Rotate90 => RotateMode.Rotate270,
                RotateMode.Rotate180 => RotateMode.None,
                RotateMode.Rotate270 => RotateMode.Rotate90,
                _ => rotate
            };
            flipH = false;
            flipV = false;
        }

        FlipMode flip = flipH ? FlipMode.Horizontal : flipV ? FlipMode.Vertical : FlipMode.None;
        Image<Bgra32> transformed = source.Image.Clone(ctx =>
        {
            if (rotate != RotateMode.None || flip != FlipMode.None)
            {
                ctx.RotateFlip(rotate, flip);
            }
        });
        slot.Initialize(new ManagedWicBitmap(transformed, source.Format, source.DpiX, source.DpiY));
        return 0;
    }

    /// <summary>Creates a transparent Pbgra32 bitmap token backing a <c>RenderTargetBitmap</c>.</summary>
    public static int CreateRenderTargetBitmap(
        int pixelWidth,
        int pixelHeight,
        double dpiX,
        double dpiY,
        out nint bitmapToken)
    {
        bitmapToken = 0;
        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        Image<Bgra32> image = new(Configuration.Default, pixelWidth, pixelHeight, new Bgra32(0, 0, 0, 0));
        ManagedWicBitmap? bitmap = new(image, WicPixelFormat.Pbgra32, dpiX > 0 ? dpiX : 96, dpiY > 0 ? dpiY : 96);
        try
        {
            bitmapToken = WicHandleTable.Create(bitmap);
            bitmap = null;
            return 0;
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    /// <summary>Clears every pixel of a <c>RenderTargetBitmap</c> token to transparent black.</summary>
    public static int RenderTargetBitmapClear(nint bitmapToken)
    {
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        bitmap.Image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                accessor.GetRowSpan(y).Clear();
            }
        });
        return 0;
    }

    /// <summary>
    /// Composites a premultiplied RGBA8 readback buffer (from an offscreen Vulkan render) over
    /// an existing <c>RenderTargetBitmap</c> token using premultiplied src-over, matching WPF's
    /// accumulating <c>RenderTargetBitmap.Render(visual)</c> semantics.
    /// </summary>
    public static int RenderTargetBitmapCompositeRgba(nint bitmapToken, ReadOnlySpan<byte> premulRgba, int width, int height)
    {
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        int copyW = Math.Min(width, bitmap.PixelWidth);
        int copyH = Math.Min(height, bitmap.PixelHeight);
        if (copyW <= 0 || copyH <= 0 || premulRgba.Length < width * height * 4)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        byte[] sourceBytes = premulRgba.ToArray();
        bitmap.Image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < copyH; y++)
            {
                Span<Bgra32> row = accessor.GetRowSpan(y);
                int rowStart = y * width * 4;
                for (int x = 0; x < copyW; x++)
                {
                    int o = rowStart + (x * 4);
                    byte sr = sourceBytes[o];
                    byte sg = sourceBytes[o + 1];
                    byte sb = sourceBytes[o + 2];
                    byte sa = sourceBytes[o + 3];
                    if (sa == 0)
                    {
                        continue;
                    }

                    if (sa == 255)
                    {
                        row[x] = new Bgra32(sr, sg, sb, 255);
                        continue;
                    }

                    // Src-over in premultiplied space, then un-premultiply into straight Bgra32.
                    Bgra32 dst = row[x];
                    int da = dst.A;
                    int dr = (dst.R * da + 127) / 255;
                    int dg = (dst.G * da + 127) / 255;
                    int db = (dst.B * da + 127) / 255;

                    int invSa = 255 - sa;
                    int outA = sa + ((da * invSa + 127) / 255);
                    if (outA <= 0)
                    {
                        row[x] = default;
                        continue;
                    }

                    int outPr = sr + ((dr * invSa + 127) / 255);
                    int outPg = sg + ((dg * invSa + 127) / 255);
                    int outPb = sb + ((db * invSa + 127) / 255);
                    byte ur = (byte)Math.Min(255, ((outPr * 255) + (outA / 2)) / outA);
                    byte ug = (byte)Math.Min(255, ((outPg * 255) + (outA / 2)) / outA);
                    byte ub = (byte)Math.Min(255, ((outPb * 255) + (outA / 2)) / outA);
                    row[x] = new Bgra32(ur, ug, ub, (byte)Math.Min(255, outA));
                }
            }
        });
        return 0;
    }

    /// <summary>Creates a blank writable bitmap token for <c>WriteableBitmap</c>.</summary>
    public static int CreateDoubleBufferedBitmap(
        int pixelWidth,
        int pixelHeight,
        double dpiX,
        double dpiY,
        WicPixelFormat format,
        out nint bitmapToken)
    {
        bitmapToken = 0;
        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        Image<Bgra32> image = new(pixelWidth, pixelHeight);
        ManagedWicBitmap? bitmap = new(image, format, dpiX > 0 ? dpiX : 96, dpiY > 0 ? dpiY : 96);
        try
        {
            _ = bitmap.EnsureBackBuffer();
            bitmapToken = WicHandleTable.Create(bitmap);
            bitmap = null;
            return 0;
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    /// <summary>Returns an AddRef'd backbuffer bitmap token and byte size for <c>WriteableBitmap</c>.</summary>
    public static int DoubleBufferedBitmapGetBackBuffer(nint doubleBufferedToken, out nint backBufferToken, out uint bufferSize)
    {
        backBufferToken = 0;
        bufferSize = 0;
        if (ResolveBitmap(doubleBufferedToken) is not { } bitmap)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        (_, _, int size) = bitmap.EnsureBackBuffer();
        WicHandleTable.AddRef(doubleBufferedToken);
        backBufferToken = doubleBufferedToken;
        bufferSize = (uint)size;
        return 0;
    }

    /// <summary>Locks a bitmap's pinned native backbuffer (<c>IWICBitmap.Lock</c>).</summary>
    public static int BitmapLock(nint bitmapToken, int x, int y, int width, int height, out nint lockToken)
    {
        lockToken = 0;
        if (ResolveBitmap(bitmapToken) is not { } bitmap)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        if (x < 0 || y < 0 || width <= 0 || height <= 0 ||
            x > bitmap.PixelWidth || y > bitmap.PixelHeight ||
            width > bitmap.PixelWidth - x || height > bitmap.PixelHeight - y)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        (nint basePtr, int stride, int totalSize) = bitmap.EnsureBackBuffer();
        int bpp = ManagedWicBitmap.BytesPerPixelForFormat(bitmap.Format);
        int byteOffset = checked((y * stride) + (x * bpp));
        int lockSize = checked(totalSize - byteOffset);
        ManagedWicBitmapLock? bitmapLock = new(bitmap, basePtr + byteOffset, stride, lockSize);
        try
        {
            lockToken = WicHandleTable.Create(bitmapLock);
            bitmapLock = null;
            return 0;
        }
        finally
        {
            bitmapLock?.Dispose();
        }
    }

    /// <summary>Returns the locked buffer stride in bytes (<c>IWICBitmapLock.GetStride</c>).</summary>
    public static int BitmapLockGetStride(nint lockToken, out uint stride)
    {
        stride = 0;
        if (WicHandleTable.TryGet<ManagedWicBitmapLock>(lockToken) is not { } bitmapLock)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        stride = (uint)bitmapLock.Stride;
        return 0;
    }

    /// <summary>Returns the locked buffer pointer and size (<c>IWICBitmapLock.GetDataPointer</c>).</summary>
    public static int BitmapLockGetDataPointer(nint lockToken, out uint bufferSize, out nint dataPointer)
    {
        bufferSize = 0;
        dataPointer = 0;
        if (WicHandleTable.TryGet<ManagedWicBitmapLock>(lockToken) is not { } bitmapLock)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        bufferSize = (uint)bitmapLock.BufferSize;
        dataPointer = bitmapLock.DataPointer;
        return 0;
    }

    /// <summary>
    /// Encodes one or more bitmap tokens to <paramref name="stream"/> in the requested container
    /// format using ImageSharp encoders (PNG, JPEG, BMP, GIF, TIFF, WebP).
    /// </summary>
    public static int EncodeFrames(Stream stream, WicContainerFormat format, ReadOnlySpan<nint> frameTokens, int jpegQuality = 75)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (frameTokens.IsEmpty)
        {
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        if (ResolveBitmap(frameTokens[0]) is not { } first)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        IImageEncoder encoder = format switch
        {
            WicContainerFormat.Png => new PngEncoder(),
            WicContainerFormat.Jpeg => new JpegEncoder { Quality = Math.Clamp(jpegQuality, 1, 100) },
            WicContainerFormat.Bmp => new BmpEncoder(),
            WicContainerFormat.Gif => new GifEncoder(),
            WicContainerFormat.Tiff => new TiffEncoder(),
            WicContainerFormat.Webp => new WebpEncoder(),
            _ => throw new NotSupportedException($"Encoding container format '{format}' is not supported.")
        };

        if (frameTokens.Length == 1 || format is not (WicContainerFormat.Gif or WicContainerFormat.Tiff))
        {
            first.Image.Save(stream, encoder);
            return 0;
        }

        using Image<Bgra32> combined = first.Image.Clone();
        for (int i = 1; i < frameTokens.Length; i++)
        {
            if (ResolveBitmap(frameTokens[i]) is not { } next)
            {
                return unchecked((int)0x80004003); // E_POINTER
            }

            _ = combined.Frames.AddFrame(next.Image.Frames[next.FrameIndex]);
        }

        combined.Save(stream, encoder);
        return 0;
    }

    /// <summary>Resolves a bitmap token, following format-converter and transform slots to their bitmap.</summary>
    private static ManagedWicBitmap? ResolveBitmap(nint token)
    {
        return WicHandleTable.TryGet<ManagedWicBitmap>(token) is { } bitmap
            ? bitmap
            : WicHandleTable.TryGet<ManagedFormatConverter>(token) is { Source: not null } converter
                ? converter.Source
                : WicHandleTable.TryGet<ManagedWicTransformSlot>(token) is { Bitmap: not null } transform
                    ? transform.Bitmap
                    : null;
    }

    private static WicContainerFormat DetectContainerFormat(IImageFormat? format)
    {
        return format switch
        {
            null => WicContainerFormat.Unknown,
            _ when format.Name.Equals("BMP", StringComparison.OrdinalIgnoreCase) => WicContainerFormat.Bmp,
            _ when format.Name.Equals("GIF", StringComparison.OrdinalIgnoreCase) => WicContainerFormat.Gif,
            _ when format.Name.Equals("ICO", StringComparison.OrdinalIgnoreCase) => WicContainerFormat.Ico,
            _ when format.Name.Equals("JPEG", StringComparison.OrdinalIgnoreCase) => WicContainerFormat.Jpeg,
            _ when format.Name.Equals("PNG", StringComparison.OrdinalIgnoreCase) => WicContainerFormat.Png,
            _ when format.Name.Equals("TIFF", StringComparison.OrdinalIgnoreCase) => WicContainerFormat.Tiff,
            _ when format.Name.Equals("WEBP", StringComparison.OrdinalIgnoreCase) => WicContainerFormat.Webp,
            _ => WicContainerFormat.Unknown
        };
    }
}
