using System.Text.Json;
using JetBrains.Annotations;

namespace Nova.Classification;

/// <summary>
/// Win32 <c>GetStringTypeEx</c>-style character classification, read from the baked
/// <c>CharTypes.json</c> resource embedded in this assembly. The vendored WPF's
/// <c>SelectionWordBreaker</c> classifies through this on Linux; the returned bits honor the
/// CT_CTYPE1/CT_CTYPE3 constants the word breaker reads.
/// </summary>
/// <remarks>
/// The tables are generated once by <c>tools/Nova.Classification.Generator</c> (from the same ICU
/// data as the classification tables) and committed. This type never binds to ICU and has no
/// fallback path: a host without ICU 78 is fully supported, and a host with ICU 78 behaves
/// identically.
/// </remarks>
[PublicAPI]
public static class CharTypeClassifier
{
    private const uint CtCtype1 = 1;
    private const uint CtCtype3 = 4;

    private static readonly Lazy<CharTypeTables> Baked = new(Load, isThreadSafe: true);

    /// <summary>
    /// Classifies each UTF-16 code unit of <paramref name="source"/> into
    /// <paramref name="types"/> (same length) using <paramref name="infoType"/>'s bit
    /// vocabulary (<c>CT_CTYPE1</c> = 1 or <c>CT_CTYPE3</c> = 4).
    /// </summary>
    public static void GetStringType(uint infoType, ReadOnlySpan<char> source, Span<ushort> types)
    {
        if (types.Length < source.Length)
        {
            throw new ArgumentException("Destination types span must be at least as long as source.", nameof(types));
        }

        ushort[] table = infoType switch
        {
            CtCtype1 => Baked.Value.Ctype1,
            CtCtype3 => Baked.Value.Ctype3,
            _ => throw new ArgumentOutOfRangeException(
                nameof(infoType),
                infoType,
                "Only CT_CTYPE1 (1) and CT_CTYPE3 (4) are supported.")
        };

        for (int i = 0; i < source.Length; i++)
        {
            types[i] = table[source[i]];
        }
    }

    private static CharTypeTables Load()
    {
        using Stream stream = BakedTables.Open(BakedTables.CharTypesResource);
        CharTypesDocument document =
            JsonSerializer.Deserialize(stream, BakedTablesJsonContext.Default.CharTypesDocument)
            ?? throw new InvalidDataException($"{BakedTables.CharTypesResource} is empty");

        Validate(document);
        return new CharTypeTables(
            DecodeRuns(document.CtCtype1, "ctCtype1"),
            DecodeRuns(document.CtCtype3, "ctCtype3"));
    }

    private static void Validate(CharTypesDocument document)
    {
        if (document.Format != BakedTables.CharTypesFormat)
        {
            throw new InvalidDataException(
                $"{BakedTables.CharTypesResource} carries format '{document.Format}' " +
                $"({document.Source}), expected '{BakedTables.CharTypesFormat}'");
        }

        if (document.CodeUnits != BakedTables.CodeUnitCount)
        {
            throw new InvalidDataException(
                $"{BakedTables.CharTypesResource} covers {document.CodeUnits} code units, " +
                $"this build expects {BakedTables.CodeUnitCount}");
        }
    }

    private static ushort[] DecodeRuns(string[] rows, string propertyName)
    {
        ushort[] values = new ushort[BakedTables.CodeUnitCount];
        int index = 0;
        foreach (string row in rows)
        {
            (int value, int runLength) = CsvShorts.ParseRun(row);
            int end = index + runLength;
            if (value is < 0 or > ushort.MaxValue || runLength < 1 || end > values.Length)
            {
                throw new InvalidDataException(
                    $"{BakedTables.CharTypesResource} {propertyName} row '{row}' is out of range at code unit {index}");
            }

            values.AsSpan(index, runLength).Fill((ushort)value);
            index = end;
        }

        return index == values.Length
            ? values
            : throw new InvalidDataException(
                $"{BakedTables.CharTypesResource} {propertyName} covers {index} code units, expected {values.Length}");
    }

    /// <summary>The decoded CT_CTYPE1 / CT_CTYPE3 tables, indexed by UTF-16 code unit.</summary>
    private sealed class CharTypeTables(ushort[] ctype1, ushort[] ctype3)
    {
        public ushort[] Ctype1 { get; } = ctype1;

        public ushort[] Ctype3 { get; } = ctype3;
    }
}
