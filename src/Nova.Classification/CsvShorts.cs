using System.Globalization;

namespace Nova.Classification;

/// <summary>
/// Decodes the comma-separated rows the baked table resources are written in: one JSON line per
/// page, attribute row, or run-length pair.
/// </summary>
internal static class CsvShorts
{
    /// <summary>Number of values encoded in <paramref name="row"/>.</summary>
    public static int Count(ReadOnlySpan<char> row)
    {
        return 1 + row.Count(',');
    }

    /// <summary>
    /// Fills <paramref name="destination"/>, requiring the row to hold exactly that many values.
    /// </summary>
    public static void Fill(ReadOnlySpan<char> row, Span<short> destination)
    {
        int index = 0;
        while (true)
        {
            int comma = row.IndexOf(',');
            ReadOnlySpan<char> token = comma < 0 ? row : row[..comma];
            if (token.IsEmpty || index >= destination.Length)
            {
                throw new InvalidDataException($"baked table row has an unexpected element count: '{row}'");
            }

            destination[index++] = short.Parse(token, CultureInfo.InvariantCulture);
            if (comma < 0)
            {
                break;
            }

            row = row[(comma + 1)..];
        }

        if (index != destination.Length)
        {
            throw new InvalidDataException($"baked table row holds {index} values, expected {destination.Length}");
        }
    }

    /// <summary>
    /// Parses a two-value row as <see cref="int"/>s, for run-length rows whose run can exceed
    /// <see cref="short.MaxValue"/>.
    /// </summary>
    public static (int Value, int RunLength) ParseRun(ReadOnlySpan<char> row)
    {
        int comma = row.IndexOf(',');
        return comma <= 0 || row[(comma + 1)..].Contains(',')
            ? throw new InvalidDataException($"baked run-length row must hold exactly two values: '{row}'")
            : (ParseInt(row[..comma]), ParseInt(row[(comma + 1)..]));
    }

    private static int ParseInt(ReadOnlySpan<char> token)
    {
        return int.Parse(token, CultureInfo.InvariantCulture);
    }
}
