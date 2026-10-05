namespace Nova.Classification;

/// <summary>
/// Identifiers of the baked Unicode tables embedded in this assembly and committed under
/// <c>src/Nova.Classification/Resources</c>. The generator
/// (<c>tools/Nova.Classification.Generator</c>) writes those files; the readers validate the
/// <c>format</c> field they carry, so a hand-edited or stale resource fails loudly instead of
/// silently changing classification.
/// </summary>
internal static class BakedTables
{
    /// <summary>Resource name of the WPF classification tables.</summary>
    public const string ClassificationTablesResource = "Nova.Classification.Resources.ClassificationTables.json";

    /// <summary>File name of the WPF classification tables under the <c>Resources</c> directory.</summary>
    public const string ClassificationTablesFileName = "ClassificationTables.json";

    /// <summary>Format marker the classification-tables resource must carry.</summary>
    public const string ClassificationTablesFormat = "nova.classification-tables/1";

    /// <summary>Resource name of the Win32 <c>GetStringTypeEx</c> tables.</summary>
    public const string CharTypesResource = "Nova.Classification.Resources.CharTypes.json";

    /// <summary>File name of the Win32 <c>GetStringTypeEx</c> tables under the <c>Resources</c> directory.</summary>
    public const string CharTypesFileName = "CharTypes.json";

    /// <summary>Format marker the char-types resource must carry.</summary>
    public const string CharTypesFormat = "nova.char-types/1";

    /// <summary>Number of UTF-16 code units a baked char-type table covers.</summary>
    public const int CodeUnitCount = char.MaxValue + 1;

    /// <summary>
    /// Opens an embedded baked-table resource, failing loudly when the assembly was built without
    /// it (the resources are committed under <c>Resources/</c> and embedded by the project file).
    /// </summary>
    public static Stream Open(string resourceName)
    {
        System.Reflection.Assembly assembly = typeof(BakedTables).Assembly;
        return assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"embedded resource '{resourceName}' is missing from '{assembly.GetName().Name}'; " +
                "regenerate the baked tables with the Nova.Classification.Generator project.");
    }
}
