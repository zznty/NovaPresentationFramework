using System.Runtime.InteropServices;

namespace Nova.Classification.Generator;

/// <summary>
/// The complete ICU <c>libicuuc</c> surface the generator consumes.
/// </summary>
/// <remarks>
/// ICU renames every exported symbol with the major-version suffix
/// (<c>U_ICU_ENTRY_POINT_RENAME(x) = x ## _78</c>, <c>uvvernum.h</c>), so these entry points
/// bind to ICU 78 and nothing else. That band coupling is the reason the generator — and not
/// the shipped <c>Nova.Classification</c> assembly — is the only thing that talks to ICU.
/// </remarks>
internal static partial class Icu
{
    private const string NativeLibrary = "icuuc";

    /// <summary>The ICU library version this generator bound to, e.g. <c>78.3.0.0</c>.</summary>
    public static string LibraryVersion => GetVersion();

    /// <summary>The Unicode version of ICU's data, e.g. <c>17.0.0.0</c>.</summary>
    public static string UnicodeVersion => GetUnicodeVersion();

    private static unsafe string GetVersion()
    {
        byte* info = stackalloc byte[4];
        UGetVersion(info);
        return $"{info[0]}.{info[1]}.{info[2]}.{info[3]}";
    }

    private static unsafe string GetUnicodeVersion()
    {
        byte* info = stackalloc byte[4];
        UGetUnicodeVersion(info);
        return $"{info[0]}.{info[1]}.{info[2]}.{info[3]}";
    }

    [LibraryImport(NativeLibrary, EntryPoint = "u_charType_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial sbyte UCharType(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_charDirection_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int UCharDirection(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isMirrored_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial sbyte UIsMirrored(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isupper_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsUpper(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_islower_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsLower(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isdigit_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsDigit(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isspace_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsSpace(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isblank_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsBlank(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_ispunct_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsPunct(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isalpha_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsAlpha(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isxdigit_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsXDigit(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_isdefined_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsDefined(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_iscntrl_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial byte UIsCntrl(int c);

    [LibraryImport(NativeLibrary, EntryPoint = "u_getIntPropertyValue_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int UGetIntPropertyValue(int c, int property);

    [LibraryImport(NativeLibrary, EntryPoint = "u_getVersion_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial void UGetVersion(byte* versionInfo);

    [LibraryImport(NativeLibrary, EntryPoint = "u_getUnicodeVersion_78")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial void UGetUnicodeVersion(byte* versionInfo);
}
