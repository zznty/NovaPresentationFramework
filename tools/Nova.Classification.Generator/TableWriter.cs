using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Nova.Classification.Generator;

/// <summary>
/// Serializes generated tables to the JSON documents the shipped <c>Nova.Classification</c>
/// assembly embeds.
/// </summary>
/// <remarks>
/// Every bulk sequence is written as an array of comma-separated rows, one row per JSON line:
/// a plane holds 256 page rows, a page is either a single class ID (WPF sentinel semantics) or
/// 256 class IDs, and the CT_CTYPE tables are <c>value,runLength</c> pairs. Committing the result
/// means a regeneration diff shows exactly which page or run changed, at ~4 bytes per class ID.
/// </remarks>
internal static class TableWriter
{
    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        // Emit metadata verbatim rather than as \uXXXX escapes.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Writes the WPF classification tables.</summary>
    public static byte[] WriteClassificationTables(ClassificationTableData data, string icuVersion, string unicodeVersion)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            writer.WriteStartObject();
            writer.WriteString("format", BakedTables.ClassificationTablesFormat);
            WriteSource(writer, icuVersion, unicodeVersion);
            writer.WriteNumber("classLimit", (int)UnicodeClass.Max);
            writer.WriteNumber("classCount", data.Attributes.Length);

            writer.WriteStartArray("attributes");
            Span<short> row = stackalloc short[6];
            foreach (CharacterAttributeRow attribute in data.Attributes)
            {
                row[0] = attribute.Script;
                row[1] = attribute.ItemClass;
                row[2] = (short)attribute.Flags;
                row[3] = attribute.BreakType;
                row[4] = attribute.BiDi;
                row[5] = attribute.LineBreak;
                writer.WriteStringValue(CommaSeparated(row));
            }

            writer.WriteEndArray();

            writer.WriteStartArray("planes");
            foreach (short[][] plane in data.Planes)
            {
                writer.WriteStartArray();
                foreach (short[] page in plane)
                {
                    writer.WriteStringValue(CommaSeparated(page));
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Writes the CT_CTYPE1 / CT_CTYPE3 tables.</summary>
    public static byte[] WriteCharTypes(CharTypeData data, string icuVersion, string unicodeVersion)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            writer.WriteStartObject();
            writer.WriteString("format", BakedTables.CharTypesFormat);
            WriteSource(writer, icuVersion, unicodeVersion);
            writer.WriteNumber("codeUnits", BakedTables.CodeUnitCount);
            WriteRunLengthEncoded(writer, "ctCtype1", data.Ctype1);
            WriteRunLengthEncoded(writer, "ctCtype3", data.Ctype3);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteSource(Utf8JsonWriter writer, string icuVersion, string unicodeVersion)
    {
        writer.WriteStartObject("source");
        writer.WriteString("icu", icuVersion);
        writer.WriteString("unicode", unicodeVersion);
        writer.WriteEndObject();
    }

    /// <summary>
    /// Writes a <c>value,runLength</c> row per run. The CT_CTYPE tables are overwhelmingly long
    /// constant runs, so this is the difference between 131,072 class IDs and a few thousand.
    /// </summary>
    private static void WriteRunLengthEncoded(Utf8JsonWriter writer, string propertyName, ushort[] values)
    {
        writer.WriteStartArray(propertyName);
        int index = 0;
        while (index < values.Length)
        {
            ushort value = values[index];
            int runLength = 1;
            while (index + runLength < values.Length && values[index + runLength] == value)
            {
                runLength++;
            }

            writer.WriteStringValue(RunLengthRow(value, runLength));
            index += runLength;
        }

        writer.WriteEndArray();
    }

    private static string RunLengthRow(ushort value, int runLength)
    {
        return string.Concat(
            value.ToString(CultureInfo.InvariantCulture),
            ",",
            runLength.ToString(CultureInfo.InvariantCulture));
    }

    private static string CommaSeparated(ReadOnlySpan<short> values)
    {
        StringBuilder builder = new(values.Length * 4);
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                _ = builder.Append(',');
            }

            _ = builder.Append(values[i].ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }
}
