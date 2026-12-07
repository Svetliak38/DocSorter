using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace DocSorter.Core;

/// <summary>реестр: соответствие «номер КТК (контейнера) → собственник».</summary>
public static class CouRegistry
{
    private static readonly string[] ContainerColumns =
    {
        "номер контейнера", "номер ктк", "ктк", "контейнер", "container number", "container no", "container",
    };

    private static readonly string[] OwnerColumns =
    {
        "собственник", "владелец", "собственник контейнера", "owner", "owner name",
    };

    private static readonly Regex ContainerPattern = new("^[A-Z]{4}[0-9]{7}$", RegexOptions.Compiled);

    public static Dictionary<string, string> Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Не найден файл реестр: {path}", path);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var result = extension is ".xlsx" or ".xlsm"
            ? LoadExcel(path)
            : LoadCsv(path);

        if (result.Count == 0)
            throw new InvalidDataException(
                "В реестр не найдено ни одной пары «номер контейнера — собственник». " +
                "Проверьте колонки «Номер контейнера» и «Собственник».");

        return result;
    }

    private static Dictionary<string, string> LoadExcel(string path)
    {
        using var workbook = OpenWorkbook(path);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sheet in workbook.Worksheets)
        {
            var rows = ReadSheet(sheet);
            if (rows.Count < 2) continue;
            AddRows(rows, result, canonical);
        }

        return result;
    }

    private static Dictionary<string, string> LoadCsv(string path)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        var rows = new List<string[]>();
        var separator = lines.FirstOrDefault(line => line.Contains(';')) != null ? ';'
            : lines.FirstOrDefault(line => line.Contains('\t')) != null ? '\t' : ',';

        foreach (var line in lines)
        {
            if (line.Trim().Length == 0) continue;
            rows.Add(line.Split(separator).Select(value => value.Trim('"', ' ')).ToArray());
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (rows.Count > 0) AddRows(rows, result, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        return result;
    }

    private static void AddRows(
        List<string[]> rows,
        Dictionary<string, string> result,
        Dictionary<string, string> canonicalOwners)
    {
        var header = rows[0].Select(value => value.Trim().ToLowerInvariant()).ToList();
        var containerIndex = FindColumn(header, ContainerColumns);
        var ownerIndex = FindColumn(header, OwnerColumns);

        if (containerIndex < 0 || ownerIndex < 0) return;

        foreach (var row in rows.Skip(1))
        {
            var container = NormalizeContainer(Get(row, containerIndex));
            var owner = NormalizeOwner(Get(row, ownerIndex));
            if (owner.Length == 0) continue;

            // «Реф партнер» и «Реф Партнер» — один собственник: берём первое написание
            if (!canonicalOwners.TryGetValue(owner, out var canonical))
            {
                canonical = owner;
                canonicalOwners[owner] = owner;
            }

            if (container.Length == 0) continue;
            if (!ContainerPattern.IsMatch(container)) continue;

            result[container] = canonical;
        }
    }

    private static List<string[]> ReadSheet(IXLWorksheet sheet)
    {
        var rows = new List<string[]>();
        foreach (var row in sheet.RowsUsed())
        {
            var lastColumn = row.LastCellUsed()?.Address.ColumnNumber ?? 1;
            rows.Add(row.Cells(1, lastColumn).Select(cell => cell.GetFormattedString()).ToArray());
        }

        return rows;
    }

    private static string NormalizeContainer(string value)
    {
        var cleaned = new string(value.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        return cleaned.ToUpperInvariant();
    }

    private static string NormalizeOwner(string value) => Regex.Replace(value.Trim(), @"\s+", " ");

    private static int FindColumn(List<string> header, IEnumerable<string> aliases)
    {
        foreach (var alias in aliases)
        {
            var index = header.FindIndex(name => name.Contains(alias));
            if (index >= 0) return index;
        }

        return -1;
    }

    private static string Get(string[] row, int index) =>
        index >= 0 && index < row.Length ? row[index].Trim() : "";

    /// <summary>Открывает книгу из памяти; при запрете на temp подставляет записываемую папку.</summary>
    private static XLWorkbook OpenWorkbook(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            using var stream = new MemoryStream(bytes);
            return new XLWorkbook(stream);
        }
        catch (UnauthorizedAccessException)
        {
            var fallback = Path.Combine(AppContext.BaseDirectory, ".tmp");
            Directory.CreateDirectory(fallback);
            var oldTmp = Environment.GetEnvironmentVariable("TMP");
            var oldTemp = Environment.GetEnvironmentVariable("TEMP");
            Environment.SetEnvironmentVariable("TMP", fallback);
            Environment.SetEnvironmentVariable("TEMP", fallback);
            try
            {
                using var stream = new MemoryStream(bytes);
                return new XLWorkbook(stream);
            }
            finally
            {
                Environment.SetEnvironmentVariable("TMP", oldTmp);
                Environment.SetEnvironmentVariable("TEMP", oldTemp);
            }
        }
    }
}
