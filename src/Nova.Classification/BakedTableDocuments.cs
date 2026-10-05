using System.Text.Json.Serialization;

namespace Nova.Classification;

/// <summary>
/// JSON envelope of the embedded <c>ClassificationTables.json</c> resource written by
/// <c>tools/Nova.Classification.Generator</c>.
/// </summary>
internal sealed class ClassificationTablesDocument
{
    public string Format { get; set; } = string.Empty;

    public TableSourceDocument Source { get; set; } = new();

    public int ClassLimit { get; set; }

    public int ClassCount { get; set; }

    /// <summary>One comma-separated row per packed <see cref="CharacterAttributeRow"/>.</summary>
    public string[] Attributes { get; set; } = [];

    /// <summary>17 planes of 256 pages; a page row is either a single class ID or 256 of them.</summary>
    public string[][] Planes { get; set; } = [];
}

/// <summary>JSON envelope of the embedded <c>CharTypes.json</c> resource.</summary>
internal sealed class CharTypesDocument
{
    public string Format { get; set; } = string.Empty;

    public TableSourceDocument Source { get; set; } = new();

    public int CodeUnits { get; set; }

    /// <summary>CT_CTYPE1 <c>value,runLength</c> rows covering every UTF-16 code unit.</summary>
    public string[] CtCtype1 { get; set; } = [];

    /// <summary>CT_CTYPE3 <c>value,runLength</c> rows covering every UTF-16 code unit.</summary>
    public string[] CtCtype3 { get; set; } = [];
}

/// <summary>The ICU and Unicode versions a baked resource was generated from.</summary>
internal sealed class TableSourceDocument
{
    public string Icu { get; set; } = string.Empty;

    public string Unicode { get; set; } = string.Empty;

    /// <summary>Formats a version pair for diagnostics and exception messages.</summary>
    public override string ToString()
    {
        return $"ICU {Icu} / Unicode {Unicode}";
    }
}

/// <summary>Source-generated JSON contract for the baked resources (no reflection: AOT-safe).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = false)]
[JsonSerializable(typeof(ClassificationTablesDocument))]
[JsonSerializable(typeof(CharTypesDocument))]
internal sealed partial class BakedTablesJsonContext : JsonSerializerContext;
