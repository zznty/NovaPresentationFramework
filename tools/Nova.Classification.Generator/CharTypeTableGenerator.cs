namespace Nova.Classification.Generator;

/// <summary>
/// Generates the Win32 <c>GetStringTypeEx</c> classification tables (CT_CTYPE1 and CT_CTYPE3 bits
/// per UTF-16 code unit) from ICU, the same properties the word breaker's
/// <c>SelectionWordBreaker</c> reads on Windows.
/// </summary>
internal static class CharTypeTableGenerator
{
    // CT_CTYPE1 bits (Win32 C1_*).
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

    // CT_CTYPE3 bits (Win32 C3_*).
    private const ushort C3NonSpacing = 0x0001;
    private const ushort C3Diacritic = 0x0002;
    private const ushort C3VowelMark = 0x0004;
    private const ushort C3Katakana = 0x0010;
    private const ushort C3Hiragana = 0x0020;
    private const ushort C3Halfwidth = 0x0040;
    private const ushort C3Fullwidth = 0x0080;
    private const ushort C3Ideograph = 0x0100;
    private const ushort C3Kashida = 0x0200;

    // uchar.h UProperty selectors.
    private const int UcharDiacritic = 7;
    private const int UcharIdeographic = 17;
    private const int UcharEastAsianWidth = 0x1004;
    private const int UcharScript = 0x100A;

    // uchar.h UCharCategory values.
    private const sbyte UNonSpacingMark = 6;
    private const sbyte UCombiningSpacingMark = 8;

    // uscript.h UScriptCode values. KANNADA (21) sits between Hiragana and Katakana.
    private const int ScriptHiragana = 20;
    private const int ScriptKatakana = 22;
    private const int ScriptKatakanaOrHiragana = 54;

    // uchar.h UEastAsianWidth values: NEUTRAL=0, AMBIGUOUS=1, HALFWIDTH=2, FULLWIDTH=3,
    // NARROW=4, WIDE=5.
    private const int EaHalfwidth = 2;
    private const int EaFullwidth = 3;
    private const int EaWide = 5;

    /// <summary>Classifies every UTF-16 code unit for both supported info types.</summary>
    public static CharTypeData Build()
    {
        ushort[] ctype1 = new ushort[char.MaxValue + 1];
        ushort[] ctype3 = new ushort[char.MaxValue + 1];
        for (int codeUnit = 0; codeUnit <= char.MaxValue; codeUnit++)
        {
            char ch = (char)codeUnit;
            ctype1[codeUnit] = ClassifyCtype1(ch);
            ctype3[codeUnit] = ClassifyCtype3(ch);
        }

        return new CharTypeData(ctype1, ctype3);
    }

    private static ushort ClassifyCtype1(char ch)
    {
        ushort type = 0;
        if (Icu.UIsUpper(ch) != 0)
        {
            type |= C1Upper;
        }

        if (Icu.UIsLower(ch) != 0)
        {
            type |= C1Lower;
        }

        if (Icu.UIsDigit(ch) != 0)
        {
            type |= C1Digit;
        }

        if (Icu.UIsSpace(ch) != 0)
        {
            type |= C1Space;
        }

        if (Icu.UIsPunct(ch) != 0)
        {
            type |= C1Punct;
        }

        if (Icu.UIsCntrl(ch) != 0)
        {
            type |= C1Cntrl;
        }

        if (Icu.UIsBlank(ch) != 0)
        {
            type |= C1Blank;
        }

        if (Icu.UIsXDigit(ch) != 0)
        {
            type |= C1XDigit;
        }

        if (Icu.UIsAlpha(ch) != 0)
        {
            type |= C1Alpha;
        }

        if (Icu.UIsDefined(ch) != 0)
        {
            type |= C1Defined;
        }

        return type;
    }

    private static ushort ClassifyCtype3(char ch)
    {
        ushort type = 0;
        int script = Icu.UGetIntPropertyValue(ch, UcharScript);
        int width = Icu.UGetIntPropertyValue(ch, UcharEastAsianWidth);
        if (script == ScriptHiragana)
        {
            type |= C3Hiragana;
        }
        else if (script == ScriptKatakana)
        {
            type |= C3Katakana;
        }
        else if (script == ScriptKatakanaOrHiragana)
        {
            type |= C3Hiragana | C3Katakana;
        }

        if (width == EaHalfwidth)
        {
            type |= C3Halfwidth;
        }
        else if (width is EaFullwidth or EaWide)
        {
            type |= C3Fullwidth;
        }

        // The word breaker treats the CJK scripts as ideographs; the UCHAR_IDEOGRAPHIC
        // int property matches the Win32 C3_IDEOGRAPH semantics.
        if (Icu.UGetIntPropertyValue(ch, UcharIdeographic) != 0)
        {
            type |= C3Ideograph;
        }

        sbyte category = Icu.UCharType(ch);
        if (category == UNonSpacingMark)
        {
            type |= C3NonSpacing;
        }
        else if (category == UCombiningSpacingMark)
        {
            type |= C3VowelMark;
        }

        if (Icu.UGetIntPropertyValue(ch, UcharDiacritic) != 0)
        {
            type |= C3Diacritic;
        }

        if (ch == '\u0640')
        {
            type |= C3Kashida;
        }

        return type;
    }
}

/// <summary>The generated CT_CTYPE1 / CT_CTYPE3 tables, indexed by UTF-16 code unit.</summary>
/// <param name="Ctype1">CT_CTYPE1 bit vocabulary.</param>
/// <param name="Ctype3">CT_CTYPE3 bit vocabulary.</param>
internal sealed record CharTypeData(ushort[] Ctype1, ushort[] Ctype3);
