using System.Globalization;

namespace Nova.Classification.Generator;

/// <summary>
/// Regenerates the baked Unicode tables embedded in <c>Nova.Classification</c>.
/// </summary>
/// <remarks>
/// This project is the only place in the repository that binds to <c>libicuuc</c>. It writes
/// <c>src/Nova.Classification/Resources/*.json</c>, which are committed and embedded, so the
/// shipped assembly neither loads ICU nor drifts with the host's ICU major version.
/// </remarks>
internal static class Program
{
    private const string SolutionFileName = "NovaPresentationFramework.slnx";
    private const string ResourcesRelativePath = "src/Nova.Classification/Resources";

    private static int Main(string[] args)
    {
        string? outputDirectory = null;
        bool check = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--check":
                    check = true;
                    break;
                case "--out":
                    if (++i >= args.Length)
                    {
                        return Fail("--out requires a directory");
                    }

                    outputDirectory = args[i];
                    break;
                case "-h" or "--help":
                    PrintUsage();
                    return 0;
                default:
                    return Fail($"unknown argument '{args[i]}'");
            }
        }

        string directory = outputDirectory ?? DefaultResourceDirectory();
        ClassificationTableData classification = ClassificationTableGenerator.Build();
        CharTypeData charTypes = CharTypeTableGenerator.Build();

        string icuVersion = Icu.LibraryVersion;
        string unicodeVersion = Icu.UnicodeVersion;

        (string FileName, byte[] Content)[] outputs =
        [
            (BakedTables.ClassificationTablesFileName, TableWriter.WriteClassificationTables(classification, icuVersion, unicodeVersion)),
            (BakedTables.CharTypesFileName, TableWriter.WriteCharTypes(charTypes, icuVersion, unicodeVersion)),
        ];

        if (!check)
        {
            _ = Directory.CreateDirectory(directory);
        }

        foreach ((string fileName, byte[] content) in outputs)
        {
            string path = Path.Combine(directory, fileName);
            if (check)
            {
                if (!File.Exists(path))
                {
                    return Fail($"{path} is missing; run this generator");
                }

                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
                {
                    return Fail($"{path} is stale; run this generator (ICU {icuVersion}, Unicode {unicodeVersion})");
                }

                Console.WriteLine($"unchanged  {fileName} ({Size(content.Length)})");
            }
            else
            {
                File.WriteAllBytes(path, content);
                Console.WriteLine($"wrote      {fileName} ({Size(content.Length)})");
            }
        }

        int sentinelPages = 0;
        int fullPages = 0;
        foreach (short[][] plane in classification.Planes)
        {
            foreach (short[] page in plane)
            {
                if (page.Length == 1)
                {
                    sentinelPages++;
                }
                else
                {
                    fullPages++;
                }
            }
        }

        Console.WriteLine(
            $"ICU {icuVersion} / Unicode {unicodeVersion}: " +
            $"{classification.Attributes.Length.ToString(CultureInfo.InvariantCulture)} classes (limit " +
            $"{(int)UnicodeClass.Max}); pages {sentinelPages.ToString(CultureInfo.InvariantCulture)} sentinel + " +
            $"{fullPages.ToString(CultureInfo.InvariantCulture)} full; " +
            $"CT_CTYPE runs {CountRuns(charTypes.Ctype1).ToString(CultureInfo.InvariantCulture)} + " +
            $"{CountRuns(charTypes.Ctype3).ToString(CultureInfo.InvariantCulture)}");

        return 0;
    }

    private static int CountRuns(ushort[] values)
    {
        int runs = values.Length == 0 ? 0 : 1;
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] != values[i - 1])
            {
                runs++;
            }
        }

        return runs;
    }

    private static string Size(int bytes)
    {
        return bytes < 1024
            ? $"{bytes.ToString(CultureInfo.InvariantCulture)} B"
            : $"{(bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture)} KiB";
    }

    /// <summary>Locates <c>src/Nova.Classification/Resources</c> by walking up to the solution file.</summary>
    private static string DefaultResourceDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
        {
            directory = directory.Parent;
        }

        return directory is null
            ? throw new InvalidOperationException(
                $"'{SolutionFileName}' not found above '{AppContext.BaseDirectory}'; pass --out <directory>.")
            : Path.Combine(directory.FullName, ResourcesRelativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"error: {message}");
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            Regenerates the baked Nova.Classification Unicode tables from the system ICU.

              dotnet run --project tools/Nova.Classification.Generator -- [options]

              --out <dir>   Write to <dir> instead of src/Nova.Classification/Resources.
              --check       Verify the committed resources match this ICU, without writing.
              -h, --help    Show this help.

            Requires ICU 78 (the entry points are version-suffixed, e.g. u_charType_78).
            """);
    }
}
