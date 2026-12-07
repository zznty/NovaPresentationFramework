namespace Nova.Serialization.Tests;

public sealed class JournalValueSerializerTests
{
    [Theory]
    [InlineData(3.14)]
    [InlineData(42)]
    [InlineData("hello")]
    [InlineData(true)]
    public void RoundTrip_Primitives(object value)
    {
        Assert.True(TryRoundTrip(value, out object? restored));
        Assert.Equal(value, restored);
    }

    [Fact]
    public void RoundTrip_DateTime_Decimal_Enum()
    {
        Assert.True(TryRoundTrip(new DateTime(2026, 8, 26, 12, 30, 0, DateTimeKind.Utc), out object? dt));
        Assert.Equal(new DateTime(2026, 8, 26, 12, 30, 0, DateTimeKind.Utc), dt);

        Assert.True(TryRoundTrip(1.5m, out object? dec));
        Assert.Equal(1.5m, dec);

        Assert.True(TryRoundTrip(DayOfWeek.Friday, out object? day));
        Assert.Equal(DayOfWeek.Friday, day);
    }

    [Fact]
    public void RoundTrip_Struct_WithPublicProperties()
    {
        var value = new SampleStruct { X = 7, Y = -2 };
        Assert.True(TryRoundTrip(value, out object? restored));
        _ = Assert.IsType<SampleStruct>(restored);
        Assert.Equal(value, restored);
    }

    [Fact]
    public void TryRead_RejectsForeignPayload()
    {
        using var stream = new MemoryStream([1, 2, 3, 4]);
        Assert.False(JournalValueSerializer.TryRead(stream, out _));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void RoundTrip_NamedFloatingPointLiterals(double value)
    {
        Assert.True(TryRoundTrip(value, out object? restored));
        double actual = Assert.IsType<double>(restored);
        Assert.True(double.IsNaN(value) ? double.IsNaN(actual) : actual == value);
    }

    [Fact]
    public void RoundTrip_TypeConverterValue_AndNonZeroStreamPosition()
    {
        var uri = new Uri("https://example.test/page?x=1");
        Assert.True(TryRoundTrip(uri, out object? restored));
        Assert.Equal(uri, restored);

        // Non-zero MemoryStream.Position must read from Position, not byte 0.
        using var stream = new MemoryStream();
        stream.Write([0xFF, 0xFE, 0xFD, 0xFC]);
        long payloadStart = stream.Position;
        Assert.True(JournalValueSerializer.TryWrite(stream, 99));
        stream.Position = payloadStart;
        Assert.True(JournalValueSerializer.TryRead(stream, out object? fromOffset));
        Assert.Equal(99, fromOffset);
    }

    [Fact]
    public void TryRead_ResolvesTypeAcrossVersionBump()
    {
        string json = """{"t":"System.Int32, System.Private.CoreLib, Version=99.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e","v":123}""";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.True(JournalValueSerializer.TryRead(stream, out object? restored));
        Assert.Equal(123, restored);
    }

    [Fact]
    public void TryRead_ResolvesGenericTypeAcrossOuterVersionBump()
    {
        string json = """{"t":"System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib],[System.Int32, System.Private.CoreLib]], System.Private.CoreLib, Version=99.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e","v":{"a":7}}""";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.True(JournalValueSerializer.TryRead(stream, out object? restored));
        var dict = Assert.IsType<Dictionary<string, int>>(restored);
        Assert.Equal(7, dict["a"]);
    }

    [Fact]
    public void TryRead_RejectsOversizedPayloadWithoutBufferingTwice()
    {
        using var huge = new MemoryStream(new byte[JournalValueSerializer.MaxPayloadBytes + 16]);
        Assert.False(JournalValueSerializer.TryRead(huge, out object? value));
        Assert.Null(value);
    }

    [Fact]
    public void TryWrite_TypeWithAbstractMember_FallsBackToTypeConverterInsteadOfWritingUnreadableJson()
    {
        var sample = new ConvertibleWithAbstractMember("hello", new ConcretePart());
        Assert.True(TryRoundTrip(sample, out object? restored));
        var actual = Assert.IsType<ConvertibleWithAbstractMember>(restored);
        Assert.Equal("hello", actual.Tag);
    }

    private abstract class AbstractPart;

    private sealed class ConcretePart : AbstractPart;

    [System.ComponentModel.TypeConverter(typeof(ConvertibleWithAbstractMemberConverter))]
    private sealed class ConvertibleWithAbstractMember(string tag, AbstractPart part)
    {
        public string Tag { get; } = tag;
        public AbstractPart Part { get; } = part;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812", Justification = "Instantiated by TypeDescriptor")]
    private sealed class ConvertibleWithAbstractMemberConverter : System.ComponentModel.TypeConverter
    {
        public override bool CanConvertTo(System.ComponentModel.ITypeDescriptorContext? context, Type? destinationType) =>
            destinationType == typeof(string);

        public override bool CanConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, Type sourceType) =>
            sourceType == typeof(string);

        public override object? ConvertTo(System.ComponentModel.ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object? value, Type destinationType) =>
            value is ConvertibleWithAbstractMember m ? m.Tag : null;

        public override object? ConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object value) =>
            value is string s ? new ConvertibleWithAbstractMember(s, new ConcretePart()) : null;
    }

    private static bool TryRoundTrip(object value, out object? restored)
    {
        using var stream = new MemoryStream();
        if (!JournalValueSerializer.TryWrite(stream, value))
        {
            restored = null;
            return false;
        }

        stream.Position = 0;
        return JournalValueSerializer.TryRead(stream, out restored);
    }
}
