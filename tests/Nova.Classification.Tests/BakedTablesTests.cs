using System.Text.Json;

namespace Nova.Classification.Tests;

/// <summary>
/// Covers the baked resources and the readers that decode them. The shipped assembly binds to no
/// ICU entry point and keeps no fallback, so these tests are what stands between a stale or
/// corrupt resource and silently wrong character classification.
/// </summary>
public sealed class BakedTablesTests
{
    private const ushort C1Upper = 0x0001;
    private const ushort C1Lower = 0x0002;
    private const ushort C1Digit = 0x0004;
    private const ushort C1Space = 0x0008;
    private const ushort C1Punct = 0x0010;
    private const ushort C1Blank = 0x0040;

    private const ushort C3NonSpacing = 0x0001;
    private const ushort C3Diacritic = 0x0002;
    private const ushort C3Katakana = 0x0010;
    private const ushort C3Hiragana = 0x0020;
    private const ushort C3Halfwidth = 0x0040;
    private const ushort C3Fullwidth = 0x0080;
    private const ushort C3Ideograph = 0x0100;
    private const ushort C3Kashida = 0x0200;

    private const uint CtCtype1 = 1;
    private const uint CtCtype3 = 3;

    [Fact]
    public void Resources_AreEmbeddedUnderTheContractNames()
    {
        string[] names = typeof(ClassificationTableBuilder).Assembly.GetManifestResourceNames();

        Assert.Contains(BakedTables.ClassificationTablesResource, names);
        Assert.Contains(BakedTables.CharTypesResource, names);
    }

    /// <summary>
    /// Decode coverage for the classification reader: every scalar's class ID must equal the class
    /// ID its page row declares, including the 1-element sentinel pages.
    /// </summary>
    [Fact]
    public void ClassificationTables_DecodeEveryScalarFromTheResource()
    {
        ClassificationTablesDocument document = ReadClassificationDocument();
        ClassificationTables tables = ClassificationTableBuilder.Tables;

        Assert.Equal(document.ClassCount, tables.ClassCount);

        int mismatches = 0;
        int firstMismatch = -1;
        int compared = 0;
        foreach ((int scalar, ushort expected) in EnumerateDeclaredClasses(document))
        {
            compared++;
            if (tables.ClassOf(scalar) != expected)
            {
                mismatches++;
                if (firstMismatch < 0)
                {
                    firstMismatch = scalar;
                }
            }
        }

        Assert.Equal(17 * 256 * 256, compared);
        Assert.True(mismatches == 0, $"first class mismatch at U+{firstMismatch:X4} ({mismatches} total)");
    }

    /// <summary>Decode coverage for the run-length reader, over all 65,536 UTF-16 code units.</summary>
    [Fact]
    public void CharTypes_DecodeEveryCodeUnitFromTheResource()
    {
        CharTypesDocument document = ReadCharTypesDocument();

        Assert.Equal(0, CountMismatches(ExpandRuns(document.CtCtype1), CtCtype1));
        Assert.Equal(0, CountMismatches(ExpandRuns(document.CtCtype3), CtCtype3));
    }

    [Theory]
    [InlineData('A', C1Upper)]
    [InlineData('a', C1Lower)]
    [InlineData('7', C1Digit)]
    [InlineData(' ', C1Space | C1Blank)]
    [InlineData('\t', C1Space | C1Blank)]
    [InlineData(',', C1Punct)]
    public void Ctype1_ClassifiesAscii(char value, ushort expected)
    {
        Assert.Equal(expected, Classify(CtCtype1, value));
    }

    /// <summary>
    /// U+0024 is a currency symbol: ICU's <c>u_ispunct</c> covers the P* categories only, so a
    /// replacement that widened it to symbols would still classify ASCII differently.
    /// </summary>
    [Fact]
    public void Ctype1_SymbolsAreNotPunctuation()
    {
        Assert.Equal(0, Classify(CtCtype1, '$'));
        Assert.Equal(C1Punct, Classify(CtCtype1, '!'));
    }

    [Theory]
    [InlineData('あ', C3Hiragana)]
    [InlineData('漢', C3Ideograph)]
    [InlineData('\u0301', C3NonSpacing | C3Diacritic)]
    [InlineData('\u0640', C3Kashida)]
    public void Ctype3_ClassifiesNonLatin(char value, ushort expected)
    {
        Assert.Equal(expected, Classify(CtCtype3, value));
    }

    /// <summary>
    /// U+30A2 (katakana) and U+FF66 (halfwidth katakana) currently decode to no bits at all.
    /// </summary>
    /// <remarks>
    /// This preserves pre-existing behaviour of <c>CharTypeClassifier</c>, not correct Win32
    /// semantics: the generator's East Asian width constants map ICU's
    /// <c>UEastAsianWidth</c> 3 (Fullwidth) / 4 (Narrow) as "fullwidth or wide", so every Narrow
    /// character — all of ASCII — carries <see cref="C3Fullwidth"/>, while W(ide) 5 is missed and
    /// halfwidth katakana is not marked. Word breaking therefore sees ASCII as fullwidth, which
    /// <c>SelectionWordBreaker</c> folds into its ideographic class. Recorded here so the bake does
    /// not hide it; fixing the mapping is a separate, user-visible behaviour change.
    /// </remarks>
    [Theory]
    [InlineData('A', C3Fullwidth)]
    [InlineData('\uFF0F', C3Fullwidth)]
    public void Ctype3_EastAsianWidthMapping_IsUnchangedFromIcuBackedClassifier(char value, ushort expected)
    {
        Assert.Equal(expected, Classify(CtCtype3, value));
    }

    /// <summary>
    /// Neither katakana nor halfwidth katakana carries its C3 bits.
    /// </summary>
    [Fact]
    public void Ctype3_KatakanaAndHalfwidthBitsAreAbsent()
    {
        Assert.Equal(0, Classify(CtCtype3, '\u30A2'));
        Assert.Equal(0, Classify(CtCtype3, '\uFF66') & (C3Halfwidth | C3Katakana));
    }

    [Fact]
    public void CsvShorts_RejectsWrongElementCount()
    {
        short[] tooSmall = new short[2];

        _ = Assert.Throws<InvalidDataException>(() => CsvShorts.Fill("1,2,3", tooSmall));
        _ = Assert.Throws<InvalidDataException>(() => CsvShorts.Fill("1", tooSmall));
        _ = Assert.Throws<InvalidDataException>(() => CsvShorts.Fill("", tooSmall));
    }

    [Fact]
    public void CsvShorts_ParsesRowsOfEitherPageShape()
    {
        short[] sentinel = new short[1];
        CsvShorts.Fill("283", sentinel);
        Assert.Equal((short)283, sentinel[0]);
        Assert.Equal(1, CsvShorts.Count("283"));

        short[] page = new short[3];
        CsvShorts.Fill("4,5,6", page);
        Assert.Equal([(short)4, (short)5, (short)6], page);
        Assert.Equal(3, CsvShorts.Count("4,5,6"));
    }

    [Fact]
    public void CsvShorts_RejectsMalformedRunLengthRows()
    {
        _ = Assert.Throws<InvalidDataException>(() => CsvShorts.ParseRun("1,2,3"));
        _ = Assert.Throws<InvalidDataException>(() => CsvShorts.ParseRun(",5"));
        _ = Assert.Throws<InvalidDataException>(() => CsvShorts.ParseRun("5"));
        Assert.Equal((0, 9), CsvShorts.ParseRun("0,9"));
        Assert.Equal((16, 70000), CsvShorts.ParseRun("16,70000"));
    }

    private static ushort Classify(uint infoType, char value)
    {
        Span<ushort> types = stackalloc ushort[1];
        CharTypeClassifier.GetStringType(infoType, [value], types);
        return types[0];
    }

    private static int CountMismatches(ushort[] expected, uint infoType)
    {
        ushort[] actual = new ushort[char.MaxValue + 1];
        CharTypeClassifier.GetStringType(infoType, AllCodeUnits(), actual);
        int mismatches = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] != actual[i])
            {
                mismatches++;
            }
        }

        return mismatches;
    }

    private static ReadOnlySpan<char> AllCodeUnits()
    {
        char[] all = new char[char.MaxValue + 1];
        for (int i = 0; i < all.Length; i++)
        {
            all[i] = (char)i;
        }

        return all;
    }

    private static ushort[] ExpandRuns(string[] rows)
    {
        ushort[] values = new ushort[char.MaxValue + 1];
        int index = 0;
        foreach (string row in rows)
        {
            (int value, int runLength) = CsvShorts.ParseRun(row);
            values.AsSpan(index, runLength).Fill((ushort)value);
            index += runLength;
        }

        Assert.Equal(values.Length, index);
        return values;
    }

    private static IEnumerable<(int Scalar, ushort ClassId)> EnumerateDeclaredClasses(ClassificationTablesDocument document)
    {
        short[] page = new short[256];
        for (int plane = 0; plane < document.Planes.Length; plane++)
        {
            for (int pageIndex = 0; pageIndex < document.Planes[plane].Length; pageIndex++)
            {
                string row = document.Planes[plane][pageIndex];
                int count = CsvShorts.Count(row);
                CsvShorts.Fill(row, page.AsSpan(0, count));
                for (int cell = 0; cell < 256; cell++)
                {
                    yield return ((plane << 16) | (pageIndex << 8) | cell, (ushort)page[count == 1 ? 0 : cell]);
                }
            }
        }
    }

    private static ClassificationTablesDocument ReadClassificationDocument()
    {
        using Stream stream = BakedTables.Open(BakedTables.ClassificationTablesResource);
        return JsonSerializer.Deserialize(stream, BakedTablesJsonContext.Default.ClassificationTablesDocument)
            ?? throw new InvalidDataException("classification tables resource is empty");
    }

    private static CharTypesDocument ReadCharTypesDocument()
    {
        using Stream stream = BakedTables.Open(BakedTables.CharTypesResource);
        return JsonSerializer.Deserialize(stream, BakedTablesJsonContext.Default.CharTypesDocument)
            ?? throw new InvalidDataException("char types resource is empty");
    }
}
