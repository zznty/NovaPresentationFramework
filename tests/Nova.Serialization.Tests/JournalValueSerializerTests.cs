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
