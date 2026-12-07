using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using JetBrains.Annotations;
using Nova.Geometry;

namespace Nova.FreeType;

[PublicAPI]
public sealed unsafe partial class FontFace : IDisposable
{
    private const string NativeLibrary = "freetype";
    private const int LoadNoScale = 0x1;
    private const int LoadNoBitmap = 0x8;
    private const int LoadRender = 0x4;
    private const int LoadColor = 0x100000;
    private const int PixelModeMono = 1;
    private const int PixelModeGray = 2;
    private const int PixelModeBgra = 7;
    private const uint Os2Tag = ('O' << 24) | ('S' << 16) | ('/' << 8) | '2';

    private readonly Lock _faceLock = new();
    private int _externalRefs;
    private bool _disposed;
    private bool _deferredRegistered;

    internal FontFace()
    {
    }

    /// <summary>Synchronization lock covering this face and its owning FreeType library.</summary>
    public Lock SyncLock => Library?.SyncLock ?? _faceLock;

    /// <summary>True once <see cref="Dispose"/> has been called on this face.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>Last pixel height applied via <see cref="SetPixelSize(double)"/> or <see cref="Rasterize"/>.</summary>
    public uint CurrentPixelHeight { get; private set; }

    /// <summary>Acquires an external native reference (e.g. from HarfBuzz) so the pinned memory buffer stays valid until released.</summary>
    public bool TryAddRef()
    {
        lock (SyncLock)
        {
            if (_disposed || NativeFaceHandle == IntPtr.Zero)
            {
                return false;
            }

            _externalRefs++;
            return true;
        }
    }

    /// <summary>Releases a reference previously acquired via <see cref="TryAddRef"/>.</summary>
    public void ReleaseRef()
    {
        lock (SyncLock)
        {
            if (_externalRefs <= 0)
            {
                return;
            }

            _externalRefs--;
            if (_externalRefs == 0 && _disposed)
            {
                ReleaseNativeResourcesLocked();
                if (_deferredRegistered)
                {
                    _deferredRegistered = false;
                    Library?.ReleaseDeferredFace();
                }
            }
        }
    }

    private static readonly ConcurrentDictionary<nint, FontFace> s_live = new();

    public IntPtr NativeFaceHandle { get; internal set; }

    /// <summary>
    /// Looks up a live face by <see cref="NativeFaceHandle"/>. WPF writes that pointer
    /// into <c>MILCMD_GLYPHRUN_CREATE.pIDWriteFont</c>.
    /// </summary>
    public static bool TryGet(nint nativeHandle, [NotNullWhen(true)] out FontFace? face)
    {
        return s_live.TryGetValue(nativeHandle, out face);
    }

    internal static void RegisterLive(FontFace face)
    {
        if (face.NativeFaceHandle != IntPtr.Zero)
        {
            s_live[face.NativeFaceHandle] = face;
        }
    }

    internal static void UnregisterLive(FontFace face)
    {
        if (face.NativeFaceHandle != IntPtr.Zero)
        {
            _ = s_live.TryRemove(face.NativeFaceHandle, out _);
        }
    }

    internal GCHandle MemoryPin { get; set; }

    internal FreeTypeLibrary? Library { get; set; }

    public string FamilyName { get; internal set; } = string.Empty;

    public string StyleName { get; internal set; } = string.Empty;

    public FontFaceMetrics Metrics { get; internal set; }

    public double CapHeight { get; internal set; }

    public double XHeight { get; internal set; }

    public double UnderlinePosition { get; internal set; }

    public double UnderlineThickness { get; internal set; }

    public double StrikethroughPosition { get; internal set; }

    public double StrikethroughThickness { get; internal set; }

    public uint GetGlyphIndex(uint codepoint)
    {
        lock (SyncLock)
        {
            EnsureUsable();
            return FT_Get_Char_Index(NativeFaceHandle, codepoint);
        }
    }

    public GlyphMetrics GetDesignMetrics(uint glyphIndex)
    {
        lock (SyncLock)
        {
            EnsureUsable();
            if (FT_Load_Glyph(NativeFaceHandle, glyphIndex, LoadNoBitmap | LoadNoScale) != 0)
            {
                throw new FreeTypeException($"failed to load design metrics for glyph {glyphIndex}.");
            }

            NativeFace* face = (NativeFace*)NativeFaceHandle;
            NativeGlyphMetrics metrics = face->Glyph->Metrics;
            double width = metrics.Width;
            double height = metrics.Height;
            return new GlyphMetrics(
                glyphIndex,
                new Size(metrics.HoriAdvance, metrics.VertAdvance),
                new Rect(metrics.HoriBearingX, metrics.HoriBearingY - height, width, height));
        }
    }

    public GlyphBitmap Rasterize(uint glyphIndex, double pixelSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelSize);

        lock (SyncLock)
        {
            EnsureUsable();
            uint pixelHeight = (uint)Math.Max(1, Math.Round(pixelSize, MidpointRounding.AwayFromZero));
            int loadFlags = LoadRender;
            if (FT_Set_Pixel_Sizes(NativeFaceHandle, 0, pixelHeight) != 0)
            {
                // Fixed-size bitmap/color-emoji fonts reject FT_Set_Pixel_Sizes; select the
                // first available strike and request color rendering.
                if (FT_Select_Size(NativeFaceHandle, 0) != 0)
                {
                    throw new FreeTypeException("failed to set the face pixel size.");
                }

                loadFlags |= LoadColor;
            }

            CurrentPixelHeight = pixelHeight;

            if (FT_Load_Glyph(NativeFaceHandle, glyphIndex, loadFlags) != 0)
            {
                throw new FreeTypeException($"failed to rasterize glyph {glyphIndex}.");
            }

            NativeFace* face = (NativeFace*)NativeFaceHandle;
            NativeBitmap bitmap = face->Glyph->Bitmap;
            if (bitmap.Rows == 0 || bitmap.Width == 0)
            {
                // Whitespace glyphs (e.g. space) produce an empty bitmap: no pixels, no buffer.
                return new GlyphBitmap(new PixelSize(0, 0), 0, 0, 0, []);
            }

            if (bitmap.Buffer == IntPtr.Zero)
            {
                throw new FreeTypeException($"glyph {glyphIndex} produced an empty bitmap buffer.");
            }

            int width = (int)bitmap.Width;
            int rows = (int)bitmap.Rows;
            int absPitch = Math.Abs(bitmap.Pitch);

            if (bitmap.PixelMode == PixelModeGray)
            {
                long byteCount = (long)rows * absPitch;
                byte[] pixels = new byte[byteCount];
                if (byteCount > 0)
                {
                    Marshal.Copy(bitmap.Buffer, pixels, 0, checked((int)byteCount));
                }

                return new GlyphBitmap(new PixelSize(width, rows), face->Glyph->BitmapLeft, face->Glyph->BitmapTop, bitmap.Pitch, pixels);
            }

            if (bitmap.PixelMode == PixelModeMono)
            {
                byte[] gray = new byte[checked(width * rows)];
                byte* src = (byte*)bitmap.Buffer;
                for (int y = 0; y < rows; y++)
                {
                    byte* row = src + (y * absPitch);
                    int dstRow = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        gray[dstRow + x] = (row[x >> 3] & (0x80 >> (x & 7))) != 0 ? (byte)255 : (byte)0;
                    }
                }

                return new GlyphBitmap(new PixelSize(width, rows), face->Glyph->BitmapLeft, face->Glyph->BitmapTop, width, gray);
            }

            if (bitmap.PixelMode == PixelModeBgra)
            {
                // Color emoji / BGRA strike: extract alpha mask into the grayscale atlas so
                // rendering degrades cleanly instead of crashing.
                byte[] gray = new byte[checked(width * rows)];
                byte* src = (byte*)bitmap.Buffer;
                for (int y = 0; y < rows; y++)
                {
                    byte* row = src + (y * absPitch);
                    int dstRow = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        gray[dstRow + x] = row[(x * 4) + 3];
                    }
                }

                return new GlyphBitmap(new PixelSize(width, rows), face->Glyph->BitmapLeft, face->Glyph->BitmapTop, width, gray);
            }

            throw new FreeTypeException($"glyph {glyphIndex} produced unsupported pixel mode {bitmap.PixelMode}.");
        }
    }

    /// <summary>
    /// Extracts the vector outline of <paramref name="glyphIndex"/> scaled to
    /// <paramref name="emSize"/> in WPF Y-down coordinates (origin at baseline).
    /// </summary>
    public IReadOnlyList<GlyphOutlineCommand> ExtractOutline(uint glyphIndex, double emSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(emSize);

        lock (SyncLock)
        {
            EnsureUsable();
            if (FT_Load_Glyph(NativeFaceHandle, glyphIndex, LoadNoBitmap | LoadNoScale) != 0)
            {
                return [];
            }

            NativeFace* face = (NativeFace*)NativeFaceHandle;
            double upem = face->UnitsPerEm > 0 ? face->UnitsPerEm : 2048.0;
            double scale = emSize / upem;

            var collector = new OutlineCollector(scale);
            GCHandle handle = GCHandle.Alloc(collector);
            try
            {
                var funcs = new NativeOutlineFuncs
                {
                    MoveTo = &OnOutlineMoveTo,
                    LineTo = &OnOutlineLineTo,
                    ConicTo = &OnOutlineConicTo,
                    CubicTo = &OnOutlineCubicTo,
                    Shift = 0,
                    Delta = 0
                };
                IntPtr outlinePtr = (IntPtr)(&face->Glyph->Outline);
                int rc = FT_Outline_Decompose(outlinePtr, &funcs, (void*)GCHandle.ToIntPtr(handle));
                return rc == 0 ? collector.Commands : [];
            }
            finally
            {
                handle.Free();
            }
        }
    }

    private sealed class OutlineCollector(double scale)
    {
        public double Scale { get; } = scale;
        public List<GlyphOutlineCommand> Commands { get; } = [];
        public Point ToPoint(NativeVector* v) => new(v->X * Scale, -v->Y * Scale);
    }

    [UnmanagedCallersOnly]
    private static int OnOutlineMoveTo(NativeVector* to, void* user)
    {
        var c = (OutlineCollector)GCHandle.FromIntPtr((nint)user).Target!;
        c.Commands.Add(new GlyphOutlineCommand(GlyphOutlineCommandKind.MoveTo, c.ToPoint(to)));
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int OnOutlineLineTo(NativeVector* to, void* user)
    {
        var c = (OutlineCollector)GCHandle.FromIntPtr((nint)user).Target!;
        c.Commands.Add(new GlyphOutlineCommand(GlyphOutlineCommandKind.LineTo, c.ToPoint(to)));
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int OnOutlineConicTo(NativeVector* control, NativeVector* to, void* user)
    {
        var c = (OutlineCollector)GCHandle.FromIntPtr((nint)user).Target!;
        c.Commands.Add(new GlyphOutlineCommand(GlyphOutlineCommandKind.QuadTo, c.ToPoint(control), c.ToPoint(to)));
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int OnOutlineCubicTo(NativeVector* control1, NativeVector* control2, NativeVector* to, void* user)
    {
        var c = (OutlineCollector)GCHandle.FromIntPtr((nint)user).Target!;
        c.Commands.Add(new GlyphOutlineCommand(GlyphOutlineCommandKind.CubicTo, c.ToPoint(control1), c.ToPoint(control2), c.ToPoint(to)));
        return 0;
    }

    public bool TryGetTable(uint tag, out byte[] table)
    {
        lock (SyncLock)
        {
            EnsureUsable();
            ulong length = 0;
            if (FT_Load_Sfnt_Table(NativeFaceHandle, tag, 0, IntPtr.Zero, ref length) != 0 || length == 0)
            {
                table = [];
                return false;
            }

            byte[] buffer = new byte[length];
            fixed (byte* bufferStart = buffer)
            {
                if (FT_Load_Sfnt_Table(NativeFaceHandle, tag, 0, (IntPtr)bufferStart, ref length) != 0)
                {
                    table = [];
                    return false;
                }
            }

            table = buffer;
            return true;
        }
    }

    public void SetPixelSize(double pixelSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelSize);
        uint pixelHeight = (uint)Math.Max(1, Math.Round(pixelSize, MidpointRounding.AwayFromZero));
        SetPixelSize(pixelHeight);
    }

    public void Dispose()
    {
        lock (SyncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (NativeFaceHandle == IntPtr.Zero)
            {
                return;
            }

            Library?.Unregister(this);
            UnregisterLive(this);

            if (_externalRefs > 0)
            {
                // Defer FT_Done_Face and MemoryPin.Free until external native holders (HarfBuzz)
                // release their references, preventing native use-after-free on pinned bytes.
                if (!_deferredRegistered)
                {
                    _deferredRegistered = true;
                    Library?.RegisterDeferredFace();
                }

                return;
            }

            ReleaseNativeResourcesLocked();
        }
    }

    private void ReleaseNativeResourcesLocked()
    {
        if (NativeFaceHandle != IntPtr.Zero)
        {
            if (Library is null || !Library.IsDisposed || _deferredRegistered)
            {
                IgnoreResult(FT_Done_Face(NativeFaceHandle));
            }

            NativeFaceHandle = IntPtr.Zero;
        }

        if (MemoryPin.IsAllocated)
        {
            MemoryPin.Free();
        }
    }

    internal bool HasPixelSize
    {
        get
        {
            lock (SyncLock)
            {
                if (_disposed || NativeFaceHandle == IntPtr.Zero)
                {
                    return false;
                }

                NativeFace* face = (NativeFace*)NativeFaceHandle;
                return face->Size != 0 && ((NativeSize*)face->Size)->XScale != 0;
            }
        }
    }

    internal void SetPixelSize(uint pixelHeight)
    {
        lock (SyncLock)
        {
            EnsureUsable();
            if (FT_Set_Pixel_Sizes(NativeFaceHandle, 0, pixelHeight) != 0 &&
                FT_Select_Size(NativeFaceHandle, 0) != 0)
            {
                throw new FreeTypeException("failed to set the face pixel size.");
            }

            CurrentPixelHeight = pixelHeight;
        }
    }

    internal void RefreshMetadata()
    {
        NativeFace* face = (NativeFace*)NativeFaceHandle;
        FamilyName = face->FamilyName == null ? string.Empty : Marshal.PtrToStringUTF8((IntPtr)face->FamilyName) ?? string.Empty;
        StyleName = face->StyleName == null ? string.Empty : Marshal.PtrToStringUTF8((IntPtr)face->StyleName) ?? string.Empty;
        double units = face->UnitsPerEm > 0 ? face->UnitsPerEm : 2048.0;
        Metrics = new FontFaceMetrics(
            face->UnitsPerEm,
            face->Ascender,
            face->Descender,
            face->Height - face->Ascender + face->Descender,
            (ushort)face->NumGlyphs);

        UnderlinePosition = face->UnderlinePosition != 0 ? face->UnderlinePosition : -units / 8.0;
        UnderlineThickness = face->UnderlineThickness > 0 ? face->UnderlineThickness : Math.Max(1.0, units / 14.0);
        CapHeight = face->Ascender * 0.7;
        XHeight = face->Ascender * 0.5;
        StrikethroughPosition = face->Ascender * 0.3;
        StrikethroughThickness = Math.Max(1.0, units / 14.0);

        // Read real OS/2 metrics when present (big-endian OpenType OS/2 table):
        // yStrikeoutSize @ 26, yStrikeoutPosition @ 28, version >= 2: sxHeight @ 86, sCapHeight @ 88.
        if (TryGetTable(Os2Tag, out byte[] os2) && os2.Length >= 30)
        {
            ushort version = ReadBeUInt16(os2, 0);
            short strikeSize = ReadBeInt16(os2, 26);
            short strikePos = ReadBeInt16(os2, 28);
            if (strikeSize > 0)
            {
                StrikethroughThickness = strikeSize;
            }

            if (strikePos != 0)
            {
                StrikethroughPosition = strikePos;
            }

            if (version >= 2 && os2.Length >= 90)
            {
                short sxHeight = ReadBeInt16(os2, 86);
                short sCapHeight = ReadBeInt16(os2, 88);
                if (sxHeight > 0)
                {
                    XHeight = sxHeight;
                }

                if (sCapHeight > 0)
                {
                    CapHeight = sCapHeight;
                }
            }
        }
    }

    private static ushort ReadBeUInt16(byte[] data, int offset) => (ushort)((data[offset] << 8) | data[offset + 1]);

    private static short ReadBeInt16(byte[] data, int offset) => unchecked((short)((data[offset] << 8) | data[offset + 1]));

    private void EnsureUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed || NativeFaceHandle == IntPtr.Zero, this);
    }

    private static void IgnoreResult<T>(T _)
    {
    }

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint FT_Get_Char_Index(IntPtr face, ulong charcode);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FT_Done_Face(IntPtr face);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FT_Set_Pixel_Sizes(IntPtr face, uint pixelWidth, uint pixelHeight);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FT_Select_Size(IntPtr face, int strikeIndex);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FT_Load_Glyph(IntPtr face, uint glyphIndex, int loadFlags);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FT_Load_Sfnt_Table(IntPtr face, ulong tag, long offset, IntPtr buffer, ref ulong length);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FT_Outline_Decompose(IntPtr outline, NativeOutlineFuncs* funcInterface, void* user);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOutlineFuncs
    {
        public delegate* unmanaged<NativeVector*, void*, int> MoveTo;
        public delegate* unmanaged<NativeVector*, void*, int> LineTo;
        public delegate* unmanaged<NativeVector*, NativeVector*, void*, int> ConicTo;
        public delegate* unmanaged<NativeVector*, NativeVector*, NativeVector*, void*, int> CubicTo;
        public int Shift;
        public long Delta;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFace
    {
        public nint NumFaces;
        public nint FaceIndex;
        public nint FaceFlags;
        public nint StyleFlags;
        public nint NumGlyphs;
        public byte* FamilyName;
        public byte* StyleName;
        public int NumFixedSizes;
        public nint AvailableSizes;
        public int NumCharmaps;
        public nint Charmaps;
        public nint GenericData;
        public nint GenericFinalizer;
        public long BboxXMin;
        public long BboxYMin;
        public long BboxXMax;
        public long BboxYMax;
        public ushort UnitsPerEm;
        public short Ascender;
        public short Descender;
        public short Height;
        public short MaxAdvanceWidth;
        public short MaxAdvanceHeight;
        public short UnderlinePosition;
        public short UnderlineThickness;
        public NativeGlyphSlot* Glyph;
        public nint Size;
        public nint Charmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeGlyphSlot
    {
        public nint Library;
        public nint Face;
        public nint Next;
        public uint GlyphIndex;
        public nint GenericData;
        public nint GenericFinalizer;
        public NativeGlyphMetrics Metrics;
        public long LinearHoriAdvance;
        public long LinearVertAdvance;
        public NativeVector Advance;
        public int Format;
        public NativeBitmap Bitmap;
        public int BitmapLeft;
        public int BitmapTop;
        public NativeOutline Outline;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOutline
    {
        public ushort NumContours;
        public ushort NumPoints;
        public NativeVector* Points;
        public byte* Tags;
        public ushort* Contours;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public nint Face;
        public nint GenericData;
        public nint GenericFinalizer;
        public ushort XPpem;
        public ushort YPpem;
        public long XScale;
        public long YScale;
        public long Ascender;
        public long Descender;
        public long Height;
        public long MaxAdvance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeGlyphMetrics
    {
        public long Width;
        public long Height;
        public long HoriBearingX;
        public long HoriBearingY;
        public long HoriAdvance;
        public long VertBearingX;
        public long VertBearingY;
        public long VertAdvance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeVector
    {
        public long X;
        public long Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public uint Rows;
        public uint Width;
        public int Pitch;
        public IntPtr Buffer;
        public ushort NumGrays;
        public byte PixelMode;
        public byte PaletteMode;
        public IntPtr Palette;
    }
}
