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
    private const ushort C1Cntrl = 0x0020;
    private const ushort C1Blank = 0x0040;
    private const ushort C1XDigit = 0x0080;
    private const ushort C1Alpha = 0x0100;
    private const ushort C1Defined = 0x0200;

    private const ushort C3NonSpacing = 0x0001;
    private const ushort C3Diacritic = 0x0002;
    private const ushort C3VowelMark = 0x0004;
    private const ushort C3Katakana = 0x0010;
    private const ushort C3Hiragana = 0x0020;
    private const ushort C3Halfwidth = 0x0040;
    private const ushort C3Fullwidth = 0x0080;
    private const ushort C3Ideograph = 0x0100;
    private const ushort C3Kashida = 0x0200;

    private const uint CtCtype1 = 1;
    private const uint CtCtype2 = 2;
    private const uint CtCtype3 = 4;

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
    [InlineData('A', C1Upper | C1Alpha | C1XDigit | C1Defined)]
    [InlineData('Z', C1Upper | C1Alpha | C1Defined)]
    [InlineData('a', C1Lower | C1Alpha | C1XDigit | C1Defined)]
    [InlineData('z', C1Lower | C1Alpha | C1Defined)]
    [InlineData('7', C1Digit | C1XDigit | C1Defined)]
    [InlineData(' ', C1Space | C1Blank | C1Defined)]
    [InlineData('\t', C1Space | C1Blank | C1Cntrl | C1Defined)]
    [InlineData(',', C1Punct | C1Defined)]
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
        Assert.Equal(0, Classify(CtCtype1, '$') & C1Punct);
        Assert.NotEqual(0, Classify(CtCtype1, '$') & C1Defined);
        Assert.Equal(C1Punct, Classify(CtCtype1, '!') & C1Punct);
    }

    [Fact]
    public void GetStringType_UnsupportedInfoType_Throws()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => Classify(CtCtype2, 'A'));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => Classify(3, 'A'));
    }

    [Theory]
    [InlineData('あ', C3Hiragana | C3Fullwidth)]
    [InlineData('ア', C3Katakana | C3Fullwidth)]
    [InlineData('漢', C3Ideograph | C3Fullwidth)]
    [InlineData('\u0301', C3NonSpacing | C3Diacritic)]
    [InlineData('\u064E', C3NonSpacing | C3Diacritic)] // Arabic fatha (Mn + Diacritic outside 0300-036F)
    [InlineData('\u093E', C3VowelMark)] // Devanagari vowel sign AA (Mc)
    [InlineData('\u0640', C3Kashida)]
    public void Ctype3_ClassifiesNonLatin(char value, ushort expected)
    {
        Assert.Equal(expected, Classify(CtCtype3, value));
    }

    /// <summary>
    /// Halfwidth katakana and halfwidth Hangul carry C3_HALFWIDTH, and fullwidth forms C3_FULLWIDTH.
    /// </summary>
    [Fact]
    public void Ctype3_HalfwidthAndFullwidthForms()
    {
        Assert.Equal(C3Halfwidth | C3Katakana, Classify(CtCtype3, '\uFF66'));
        Assert.Equal(C3Halfwidth, Classify(CtCtype3, '\uFFA1')); // Halfwidth Hangul letter Kiyeok
        Assert.Equal(C3Fullwidth, Classify(CtCtype3, '\uFF0F'));
    }

    /// <summary>
    /// Narrow and neutral characters carry no East Asian width bit.
    /// </summary>
    /// <remarks>
    /// Regression guard for the two constants this mapping used to read from the wrong ICU
    /// enumerators: <c>UEastAsianWidth</c> 4 is NARROW (5 is WIDE), so ASCII used to carry
    /// <see cref="C3Fullwidth"/> — which <c>SelectionWordBreaker</c> folds into its ideographic
    /// class — and <c>UScriptCode</c> 21 is KANNADA (22 is KATAKANA), so Kannada used to carry
    /// <see cref="C3Katakana"/> while real katakana carried nothing.
    /// </remarks>
    [Theory]
    [InlineData('A')]
    [InlineData('0')]
    [InlineData(' ')]
    [InlineData('\t')]
    [InlineData('\u2028')]
    [InlineData('\u0C95')]
    public void Ctype3_NarrowNeutralAndKannadaCarryNoWidthOrKatakanaBits(char value)
    {
        Assert.Equal(0, Classify(CtCtype3, value));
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
