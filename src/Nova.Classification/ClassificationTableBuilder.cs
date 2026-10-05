using System.Text.Json;
using JetBrains.Annotations;

namespace Nova.Classification;

/// <summary>
/// WPF-private classification payload (<c>MILGetClassificationTables</c> content), read from the
/// baked resource embedded in this assembly. Produces WPF numbering, not ICU numbering.
/// </summary>
/// <remarks>
/// The tables are generated once by <c>tools/Nova.Classification.Generator</c> and committed as
/// <c>Resources/ClassificationTables.json</c>. This type never binds to ICU: entry points are
/// version-suffixed per ICU major release (<c>u_charType_78</c>), so a host library that is not
/// exactly that band would otherwise fail every text layout in
/// <c>MS.Internal.Classification</c>'s static constructor.
/// </remarks>
[PublicAPI]
public static class ClassificationTableBuilder
{
    private const int PlaneCount = 17;
    private const int PageCount = 256;
    private const int CellsPerPage = 256;
    private const int RowSize = 6;

    private static readonly Lazy<ClassificationTables> Baked = new(Load, isThreadSafe: true);
    private static readonly Lazy<ClassificationNativeTables> Native = new(PinNativeTables, isThreadSafe: true);

    /// <summary>The baked classification tables.</summary>
    public static ClassificationTables Tables => Baked.Value;

    /// <summary>
    /// Process-lifetime native pointers for <c>MS.Internal.Classification</c>.
    /// Pinned once from <see cref="Tables"/>; never disposed.
    /// </summary>
    public static ClassificationNativeTables NativeTables => Native.Value;

    private static ClassificationTables Load()
    {
        using Stream stream = BakedTables.Open(BakedTables.ClassificationTablesResource);
        ClassificationTablesDocument document =
            JsonSerializer.Deserialize(stream, BakedTablesJsonContext.Default.ClassificationTablesDocument)
            ?? throw new InvalidDataException($"{BakedTables.ClassificationTablesResource} is empty");

        Validate(document);
        return new ClassificationTables(DecodePlanes(document), DecodeAttributes(document));
    }

    private static ClassificationNativeTables PinNativeTables()
    {
        return Baked.Value.PinNative();
    }

    private static void Validate(ClassificationTablesDocument document)
    {
        if (document.Format != BakedTables.ClassificationTablesFormat)
        {
            throw new InvalidDataException(
                $"{BakedTables.ClassificationTablesResource} carries format '{document.Format}' " +
                $"({document.Source}), expected '{BakedTables.ClassificationTablesFormat}'");
        }

        if (document.ClassLimit != (int)UnicodeClass.Max)
        {
            throw new InvalidDataException(
                $"{BakedTables.ClassificationTablesResource} was generated for classLimit {document.ClassLimit}, " +
                $"this build expects {(int)UnicodeClass.Max}");
        }

        if (document.ClassCount < 1 || document.ClassCount > document.ClassLimit
            || document.ClassCount != document.Attributes.Length)
        {
            throw new InvalidDataException(
                $"{BakedTables.ClassificationTablesResource} declares {document.ClassCount} classes " +
                $"for {document.Attributes.Length} attribute rows (limit {document.ClassLimit})");
        }

        if (document.Planes.Length != PlaneCount)
        {
            throw new InvalidDataException(
                $"{BakedTables.ClassificationTablesResource} holds {document.Planes.Length} planes, expected {PlaneCount}");
        }
    }

    private static CharacterAttributeRow[] DecodeAttributes(ClassificationTablesDocument document)
    {
        CharacterAttributeRow[] attributes = new CharacterAttributeRow[document.ClassCount];
        Span<short> row = stackalloc short[RowSize];
        for (int classId = 0; classId < attributes.Length; classId++)
        {
            CsvShorts.Fill(document.Attributes[classId], row);
            attributes[classId] = new CharacterAttributeRow(
                (byte)row[0],
                (byte)row[1],
                (ushort)row[2],
                (byte)row[3],
                (byte)row[4],
                row[5]);
        }

        return attributes;
    }

    private static short[][][] DecodePlanes(ClassificationTablesDocument document)
    {
        short[][][] planes = new short[PlaneCount][][];
        for (int planeIndex = 0; planeIndex < PlaneCount; planeIndex++)
        {
            string[] pages = document.Planes[planeIndex];
            short[][] decoded = new short[PageCount][];
            for (int pageIndex = 0; pageIndex < PageCount; pageIndex++)
            {
                decoded[pageIndex] = DecodePage(pages, planeIndex, pageIndex, document.ClassCount);
            }

            planes[planeIndex] = decoded;
        }

        return planes;
    }

    private static short[] DecodePage(string[] pages, int planeIndex, int pageIndex, int classCount)
    {
        if (pages.Length != PageCount)
        {
            throw new InvalidDataException(
                $"{BakedTables.ClassificationTablesResource} plane {planeIndex} holds {pages.Length} pages, " +
                $"expected {PageCount}");
        }

        string row = pages[pageIndex];
        int count = CsvShorts.Count(row);
        if (count is not (1 or CellsPerPage))
        {
            throw new InvalidDataException(
                $"{BakedTables.ClassificationTablesResource} plane {planeIndex} page {pageIndex} holds " +
                $"{count} cells, expected 1 (sentinel) or {CellsPerPage}");
        }

        short[] cells = new short[count];
        CsvShorts.Fill(row, cells);
        for (int cell = 0; cell < cells.Length; cell++)
        {
            if (cells[cell] < 0 || cells[cell] >= classCount)
            {
                throw new InvalidDataException(
                    $"{BakedTables.ClassificationTablesResource} plane {planeIndex} page {pageIndex} cell {cell} " +
                    $"references class {cells[cell]}, outside [0, {classCount})");
            }
        }

        return cells;
    }
}
