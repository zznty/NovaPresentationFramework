using System.Runtime.InteropServices;
using System.Text;
using JetBrains.Annotations;

namespace Nova.Hunspell;

/// <summary>
/// A loaded Hunspell dictionary (an affix file plus a word-list file), wrapping the
/// system <c>libhunspell-1.7</c>. Hunspell is tri-licensed (LGPL-2.1 / GPL-2 /
/// MPL-1.1); this project consumes it under the MPL option as a dynamically
/// loaded system library — the Firefox model — see NOTICE. Loading fails cleanly
/// (a null return from <see cref="TryLoad"/>) when the library or the dictionary
/// files are missing.
/// </summary>
[PublicAPI]
public sealed unsafe partial class HunspellSpellChecker : IDisposable
{
    private const string NativeLibrary = "hunspell-1.7";

    private readonly Lock _gate = new();
    private readonly Encoding _encoding;
    private readonly bool _isUtf8;
    private IntPtr _handle;
    private bool _disposed;

    private HunspellSpellChecker(IntPtr handle)
    {
        _handle = handle;
        _encoding = ResolveDictionaryEncoding(handle);
        _isUtf8 = _encoding.CodePage == Encoding.UTF8.CodePage;
    }

    private static Encoding ResolveDictionaryEncoding(IntPtr handle)
    {
        try
        {
            IntPtr encPtr = HunspellGetDicEncoding(handle);
            string? name = encPtr == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(encPtr);
            if (!string.IsNullOrWhiteSpace(name))
            {
                if (name.Equals("UTF-8", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("UTF8", StringComparison.OrdinalIgnoreCase))
                {
                    return Encoding.UTF8;
                }

                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(name);
            }
        }
        catch (ArgumentException)
        {
        }
        catch (NotSupportedException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return Encoding.UTF8;
    }

    /// <summary>The character encoding declared by the loaded dictionary (UTF-8 by default).</summary>
    public Encoding DictionaryEncoding => _encoding;

    /// <summary>
    /// Creates a Hunspell instance from the given affix/dictionary file paths, or
    /// returns <see langword="null"/> when the native library is absent or the
    /// dictionary cannot be loaded. Both files must exist.
    /// </summary>
    public static HunspellSpellChecker? TryLoad(string affixPath, string dictionaryPath)
    {
        ArgumentNullException.ThrowIfNull(affixPath);
        ArgumentNullException.ThrowIfNull(dictionaryPath);

        // Hunspell 1.7's create succeeds lazily even when the files are missing
        // (the failure surfaces as a native crash on the first spell) — validate
        // the files up front.
        if (!File.Exists(affixPath) || !File.Exists(dictionaryPath))
        {
            return null;
        }

        try
        {
            IntPtr handle = HunspellCreate(affixPath, dictionaryPath);
            return handle == IntPtr.Zero ? null : new HunspellSpellChecker(handle);
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>True when the word is spelled correctly in this dictionary.</summary>
    public bool Spell(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isUtf8)
            {
                return HunspellSpell(_handle, word) != 0;
            }

            byte[] encoded = EncodeNullTerminated(word);
            fixed (byte* ptr = encoded)
            {
                return HunspellSpellBytes(_handle, ptr) != 0;
            }
        }
    }

    /// <summary>Adds a word to the runtime dictionary (personal/custom lexicon).</summary>
    public bool Add(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isUtf8)
            {
                return HunspellAdd(_handle, word) == 0;
            }

            byte[] encoded = EncodeNullTerminated(word);
            fixed (byte* ptr = encoded)
            {
                return HunspellAddBytes(_handle, ptr) == 0;
            }
        }
    }

    /// <summary>Removes a word from the runtime dictionary.</summary>
    public bool Remove(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isUtf8)
            {
                return HunspellRemove(_handle, word) == 0;
            }

            byte[] encoded = EncodeNullTerminated(word);
            fixed (byte* ptr = encoded)
            {
                return HunspellRemoveBytes(_handle, ptr) == 0;
            }
        }
    }

    /// <summary>The correction suggestions for a misspelled word (empty when none).</summary>
    public IReadOnlyList<string> Suggest(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var suggestions = new List<string>();
            IntPtr list;
            int count;
            if (_isUtf8)
            {
                count = HunspellSuggest(_handle, out list, word);
            }
            else
            {
                byte[] encoded = EncodeNullTerminated(word);
                fixed (byte* ptr = encoded)
                {
                    count = HunspellSuggestBytes(_handle, out list, ptr);
                }
            }

            if (count > 0 && list != IntPtr.Zero)
            {
                for (int i = 0; i < count; i++)
                {
                    IntPtr entry = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    string? text = DecodeEntry(entry);
                    if (text is not null)
                    {
                        suggestions.Add(text);
                    }
                }
            }

            if (list != IntPtr.Zero)
            {
                HunspellFreeList(_handle, ref list, count);
            }

            return suggestions;
        }
    }

    private byte[] EncodeNullTerminated(string word)
    {
        int count = _encoding.GetByteCount(word);
        byte[] buffer = new byte[count + 1];
        _ = _encoding.GetBytes(word, 0, word.Length, buffer, 0);
        buffer[count] = 0;
        return buffer;
    }

    private string? DecodeEntry(IntPtr entry)
    {
        if (entry == IntPtr.Zero)
        {
            return null;
        }

        if (_isUtf8)
        {
            return Marshal.PtrToStringUTF8(entry);
        }

        byte* p = (byte*)entry;
        int len = 0;
        while (p[len] != 0)
        {
            len++;
        }

        return _encoding.GetString(p, len);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_handle != IntPtr.Zero)
            {
                HunspellDestroy(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_create", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr HunspellCreate(string affixPath, string dictionaryPath);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_destroy")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void HunspellDestroy(IntPtr handle);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_get_dic_encoding")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr HunspellGetDicEncoding(IntPtr handle);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_spell", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellSpell(IntPtr handle, string word);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_spell")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellSpellBytes(IntPtr handle, byte* word);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_add", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellAdd(IntPtr handle, string word);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_add")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellAddBytes(IntPtr handle, byte* word);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_remove", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellRemove(IntPtr handle, string word);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_remove")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellRemoveBytes(IntPtr handle, byte* word);

    // The native Hunspell_suggest takes char*** — the ADDRESS of a slot the native
    // writes the string-array pointer into; Hunspell_free_list takes the SAME slot
    // address (header-verified: Hunspell_free_list(Hunhandle*, char***, int)) — so
    // the array pointer flows as out IntPtr / ref IntPtr between the two calls.
    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_suggest", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellSuggest(IntPtr handle, out IntPtr list, string word);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_suggest")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HunspellSuggestBytes(IntPtr handle, out IntPtr list, byte* word);

    [LibraryImport(NativeLibrary, EntryPoint = "Hunspell_free_list")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void HunspellFreeList(IntPtr handle, ref IntPtr list, int count);
}
