using System.Runtime.InteropServices;
using JetBrains.Annotations;

namespace Nova.FontConfig;

/// <summary>Safe fontconfig family resolution. Native P/Invoke stays in this assembly.</summary>
[PublicAPI]
public sealed unsafe partial class FontConfigLibrary : IDisposable
{
    private const string NativeLibrary = "fontconfig";

    private static readonly byte[] FamilyObject = "family"u8.ToArray();
    private static readonly byte[] FileObject = "file"u8.ToArray();
    private static readonly byte[] IndexObject = "index"u8.ToArray();
    private static readonly byte[] WeightObject = "weight"u8.ToArray();
    private static readonly byte[] SlantObject = "slant"u8.ToArray();
    private static readonly byte[] WidthObject = "width"u8.ToArray();

    private bool _disposed;

    private static bool s_fcInitialized;

    /// <summary>Font files registered via <see cref="RegisterAppFont"/>; applied once
    /// fontconfig is initialized.</summary>
    private static readonly List<string> AppFonts = [];

    public FontConfigLibrary()
    {
        EnsureInitialized();
        IsInitialized = true;
    }

    private static void EnsureInitialized()
    {
        lock (AppFonts)
        {
            if (!s_fcInitialized)
            {
                if (FcInit() == 0)
                {
                    throw new FontConfigException("fontconfig initialization failed.");
                }

                s_fcInitialized = true;
            }

            RegisterBundledFontsLocked();
            ReapplyAppFontsLocked();
        }
    }

    /// <summary>
    /// Registers the NPF bundle's bundled icon font (shipped as
    /// <c>fonts/NovaFluentIcons.ttf</c> next to the app) with the fontconfig
    /// configuration, so its family name resolves from the system collection — the
    /// equivalent of the Windows system font registry carrying Segoe Fluent Icons.
    /// A fixed file, not a directory scan: the port ships exactly this font.
    /// </summary>
    private static void RegisterBundledFontsLocked()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fonts", "NovaFluentIcons.ttf");
        if (!File.Exists(path))
        {
            return;
        }

        string fullPath = Path.GetFullPath(path);
        if (!AppFonts.Contains(fullPath, StringComparer.Ordinal))
        {
            AppFonts.Add(fullPath);
            _ = AddFontToConfig(fullPath);
        }
    }

    /// <summary>
    /// Registers a font file with the process fontconfig configuration so family queries can
    /// resolve it (e.g. the bundled "Nova Fluent Icons" icon font). Throws if the file is
    /// missing or fontconfig rejects it, so a broken bundle fails loudly instead of silently
    /// resolving tofu.
    /// </summary>
    public static void RegisterAppFont(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FontConfigException($"app font file not found: {fullPath}");
        }

        lock (AppFonts)
        {
            if (!s_fcInitialized)
            {
                if (FcInit() == 0)
                {
                    throw new FontConfigException("fontconfig initialization failed.");
                }

                s_fcInitialized = true;
            }

            if (!AppFonts.Contains(fullPath, StringComparer.Ordinal))
            {
                AppFonts.Add(fullPath);
            }

            if (AddFontToConfig(fullPath) == 0)
            {
                throw new FontConfigException($"fontconfig rejected app font '{fullPath}'");
            }
        }
    }

    /// <summary>
    /// Maps Windows-only Segoe icon family names to the bundled NovaFluentIcons so bare or
    /// composite family lists ("A, B") resolve on Linux.
    /// </summary>
    private static string MapSingleFamily(string family)
    {
        if (family.Equals("Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase) ||
            family.Equals("Segoe MDL2 Assets", StringComparison.OrdinalIgnoreCase))
        {
            return "Nova Fluent Icons";
        }

        return family;
    }

    private static void ReapplyAppFontsLocked()
    {
        foreach (string font in AppFonts)
        {
            _ = AddFontToConfig(font);
        }
    }

    private static int AddFontToConfig(string path)
    {
        using var file = NativeUtf8.FromString(path);
        return FcConfigAppFontAddFile(IntPtr.Zero, file.Pointer);
    }

    public bool IsInitialized { get; private set; }

    public FontMatch Match(FontQuery query)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IntPtr pattern = FcPatternCreate();
        if (pattern == IntPtr.Zero)
        {
            throw new FontConfigException("failed to create a fontconfig pattern.");
        }

        try
        {
            string[] parts = query.Family.Split(',');
            int added = 0;
            foreach (string rawPart in parts)
            {
                string trimmed = rawPart.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                using var family = NativeUtf8.FromString(MapSingleFamily(trimmed));
                if (PatternAddString(pattern, FamilyObject, family.Pointer) == 0)
                {
                    throw new FontConfigException("failed to set the family on the pattern.");
                }

                added++;
            }

            if (added == 0)
            {
                using var family = NativeUtf8.FromString(MapSingleFamily(query.Family));
                if (PatternAddString(pattern, FamilyObject, family.Pointer) == 0)
                {
                    throw new FontConfigException("failed to set the family on the pattern.");
                }
            }

            if (PatternAddInteger(pattern, WeightObject, query.Weight) == 0 ||
                PatternAddInteger(pattern, SlantObject, query.Slant) == 0 ||
                PatternAddInteger(pattern, WidthObject, query.Width) == 0)
            {
                throw new FontConfigException("failed to set the style on the pattern.");
            }

            if (FcConfigSubstitute(IntPtr.Zero, pattern, FcMatchKind.Pattern) == 0)
            {
                throw new FontConfigException("fontconfig pattern substitution failed.");
            }

            FcDefaultSubstitute(pattern);

            IntPtr match = FcFontMatch(IntPtr.Zero, pattern, out FcResult result);
            if (match == IntPtr.Zero || result != FcResult.Match)
            {
                throw new FontConfigException($"no font matched the family '{query.Family}'.");
            }

            try
            {
                return ReadMatch(match, query.Family);
            }
            finally
            {
                FcPatternDestroy(match);
            }
        }
        finally
        {
            FcPatternDestroy(pattern);
        }
    }

    /// <summary>
    /// Returns the ordered FontConfig fallback chain (<c>FcFontSort</c>) for
    /// <paramref name="query"/>, up to <paramref name="maxResults"/> unique faces.
    /// </summary>
    public IReadOnlyList<FontMatch> MatchAll(FontQuery query, int maxResults = 16)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (maxResults <= 0)
        {
            return [];
        }

        IntPtr pattern = FcPatternCreate();
        if (pattern == IntPtr.Zero)
        {
            throw new FontConfigException("failed to create a fontconfig pattern.");
        }

        IntPtr fontSet = IntPtr.Zero;
        try
        {
            string[] parts = query.Family.Split(',');
            int added = 0;
            foreach (string rawPart in parts)
            {
                string trimmed = rawPart.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                using var family = NativeUtf8.FromString(MapSingleFamily(trimmed));
                if (PatternAddString(pattern, FamilyObject, family.Pointer) == 0)
                {
                    throw new FontConfigException("failed to set the family on the pattern.");
                }

                added++;
            }

            if (added == 0)
            {
                using var family = NativeUtf8.FromString(MapSingleFamily(query.Family));
                if (PatternAddString(pattern, FamilyObject, family.Pointer) == 0)
                {
                    throw new FontConfigException("failed to set the family on the pattern.");
                }
            }

            if (PatternAddInteger(pattern, WeightObject, query.Weight) == 0 ||
                PatternAddInteger(pattern, SlantObject, query.Slant) == 0 ||
                PatternAddInteger(pattern, WidthObject, query.Width) == 0)
            {
                throw new FontConfigException("failed to set the style on the pattern.");
            }

            if (FcConfigSubstitute(IntPtr.Zero, pattern, FcMatchKind.Pattern) == 0)
            {
                throw new FontConfigException("fontconfig pattern substitution failed.");
            }

            FcDefaultSubstitute(pattern);
            fontSet = FcFontSort(IntPtr.Zero, pattern, trim: 1, IntPtr.Zero, out FcResult result);
            if (fontSet == IntPtr.Zero || result != FcResult.Match)
            {
                return [];
            }

            FcFontSetNative* set = (FcFontSetNative*)fontSet;
            List<FontMatch> matches = [];
            HashSet<(string Path, int Index)> seen = [];
            for (int i = 0; i < set->NFont && matches.Count < maxResults; i++)
            {
                try
                {
                    FontMatch m = ReadMatch(set->Fonts[i], query.Family);
                    if (seen.Add((m.FilePath, m.FaceIndex)))
                    {
                        matches.Add(m);
                    }
                }
                catch (FontConfigException)
                {
                }
            }

            return matches;
        }
        finally
        {
            if (fontSet != IntPtr.Zero)
            {
                FcFontSetDestroy(fontSet);
            }

            FcPatternDestroy(pattern);
        }
    }

    public int ListFamilies(Span<string> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IntPtr objectSet = FcObjectSetCreate();
        IntPtr pattern = FcPatternCreate();
        IntPtr fontSet = IntPtr.Zero;
        try
        {
            if (objectSet == IntPtr.Zero)
            {
                throw new FontConfigException("failed to create a fontconfig object set.");
            }

            if (pattern == IntPtr.Zero)
            {
                throw new FontConfigException("failed to create a fontconfig pattern.");
            }

            if (ObjectSetAdd(objectSet, FamilyObject) == 0)
            {
                throw new FontConfigException("failed to request the family property.");
            }

            fontSet = FcFontList(IntPtr.Zero, pattern, objectSet);
            if (fontSet == IntPtr.Zero)
            {
                throw new FontConfigException("fontconfig failed to enumerate fonts.");
            }

            {
                FcFontSetNative* set = (FcFontSetNative*)fontSet;
                HashSet<string> seen = [with(StringComparer.Ordinal)];
                int written = 0;
                for (int i = 0; i < set->NFont && written < destination.Length; i++)
                {
                    if (PatternGetString(set->Fonts[i], FamilyObject, 0, out IntPtr family) != FcResult.Match)
                    {
                        continue;
                    }

                    string name = Marshal.PtrToStringUTF8(family) ?? string.Empty;
                    if (name.Length > 0 && seen.Add(name))
                    {
                        destination[written++] = name;
                    }
                }

                return written;
            }
        }
        finally
        {
            if (fontSet != IntPtr.Zero)
            {
                FcFontSetDestroy(fontSet);
            }

            if (pattern != IntPtr.Zero)
            {
                FcPatternDestroy(pattern);
            }

            FcObjectSetDestroy(objectSet);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IsInitialized = false;
        // Never call FcFini() per instance: fontconfig's config is process-global and
        // tearing it down invalidates every other live FontConfigLibrary and registered
        // app font on concurrent threads.
    }

    private static FontMatch ReadMatch(IntPtr pattern, string fallbackFamily)
    {
        string family = PatternGetString(pattern, FamilyObject, 0, out IntPtr familyPtr) == FcResult.Match
            ? Marshal.PtrToStringUTF8(familyPtr) ?? fallbackFamily
            : fallbackFamily;

        if (PatternGetString(pattern, FileObject, 0, out IntPtr filePtr) != FcResult.Match)
        {
            throw new FontConfigException("the matched font has no file path.");
        }

        string filePath = Marshal.PtrToStringUTF8(filePtr) ?? string.Empty;
        if (filePath.Length == 0)
        {
            throw new FontConfigException("the matched font has an empty file path.");
        }

        _ = PatternGetInteger(pattern, IndexObject, 0, out int faceIndex);
        _ = PatternGetInteger(pattern, WeightObject, 0, out int weight);
        _ = PatternGetInteger(pattern, SlantObject, 0, out int slant);
        _ = PatternGetInteger(pattern, WidthObject, 0, out int width);
        return new FontMatch(family, filePath, faceIndex, weight, slant, width);
    }

    private static int PatternAddString(IntPtr pattern, byte[] objectName, IntPtr value)
    {
        fixed (byte* name = objectName)
        {
            return FcPatternAddString(pattern, name, value);
        }
    }

    private static int PatternAddInteger(IntPtr pattern, byte[] objectName, int value)
    {
        fixed (byte* name = objectName)
        {
            return FcPatternAddInteger(pattern, name, value);
        }
    }

    private static FcResult PatternGetString(IntPtr pattern, byte[] objectName, int id, out IntPtr value)
    {
        fixed (byte* name = objectName)
        {
            return FcPatternGetString(pattern, name, id, out value);
        }
    }

    private static FcResult PatternGetInteger(IntPtr pattern, byte[] objectName, int id, out int value)
    {
        fixed (byte* name = objectName)
        {
            return FcPatternGetInteger(pattern, name, id, out value);
        }
    }

    private static int ObjectSetAdd(IntPtr objectSet, byte[] objectName)
    {
        fixed (byte* name = objectName)
        {
            return FcObjectSetAdd(objectSet, name);
        }
    }

    private enum FcResult
    {
        Match = 0
    }

    private enum FcMatchKind
    {
        Pattern = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FcFontSetNative
    {
        public int NFont;
        public int SFont;
        public nint* Fonts;
    }

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FcInit();

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr FcPatternCreate();

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FcConfigAppFontAddFile(IntPtr config, IntPtr file);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FcPatternAddString(IntPtr pattern, byte* objectName, IntPtr value);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FcPatternAddInteger(IntPtr pattern, byte* objectName, int value);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FcConfigSubstitute(IntPtr config, IntPtr pattern, FcMatchKind kind);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void FcDefaultSubstitute(IntPtr pattern);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr FcFontMatch(IntPtr config, IntPtr pattern, out FcResult result);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr FcFontSort(IntPtr config, IntPtr pattern, int trim, IntPtr charSetOut, out FcResult result);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial FcResult FcPatternGetString(IntPtr pattern, byte* objectName, int id, out IntPtr value);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial FcResult FcPatternGetInteger(IntPtr pattern, byte* objectName, int id, out int value);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr FcFontList(IntPtr config, IntPtr pattern, IntPtr objectSet);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void FcFontSetDestroy(IntPtr fontSet);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr FcObjectSetCreate();

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int FcObjectSetAdd(IntPtr objectSet, byte* objectName);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void FcObjectSetDestroy(IntPtr objectSet);

    [LibraryImport(NativeLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void FcPatternDestroy(IntPtr pattern);

    private sealed class NativeUtf8(IntPtr pointer) : IDisposable
    {
        public IntPtr Pointer { get; } = pointer;

        public static NativeUtf8 FromString(string value)
        {
            return new NativeUtf8(Marshal.StringToCoTaskMemUTF8(value));
        }

        public void Dispose()
        {
            if (Pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(Pointer);
            }
        }
    }
}
