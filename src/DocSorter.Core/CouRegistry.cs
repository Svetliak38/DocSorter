using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace DocSorter.Core;

/// <summary>Результат чтения реестра: собственники, спорные и «пустые» контейнеры.</summary>
public sealed class CouRegistryData
{
    public Dictionary<string, string> Owners { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Один контейнер — разные собственники: однозначно определить нельзя.</summary>
    public HashSet<string> Ambiguous { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Контейнер есть в реестре, но собственник не указан.</summary>
    public HashSet<string> NoOwner { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Warnings { get; } = new();

    public bool TryGetValue(string key, out string value) => Owners.TryGetValue(key, out value!);

    public int Count => Owners.Count;
}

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

    /// <summary>Шапка может стоять не в первой строке: над ней бывает заголовок отчёта.</summary>
    private const int HeaderSearchRows = 10;

    public static CouRegistryData Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Не найден файл реестр: {path}", path);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var data = extension is ".xlsx" or ".xlsm"
            ? LoadExcel(path)
            : LoadCsv(path);

        if (data.Count == 0 && data.Ambiguous.Count == 0 && data.NoOwner.Count == 0)
        {
            var reason = data.Warnings.Count > 0
                ? string.Join("; ", data.Warnings.Take(3))
                : "колонки «Номер контейнера» и «Собственник» не найдены";
            throw new InvalidDataException(
                "В реестр не найдено ни одной пары «номер контейнера — собственник». " + reason + ".");
        }

        if (data.Count == 0)
        {
            // Реестр прочитан, но однозначных собственников нет: не падаем,
            // а отправляем все документы на проверку с причинами.
            data.Warnings.Add("однозначных собственников нет: все контейнеры спорные или без собственника");
        }

        return data;
    }

    private static CouRegistryData LoadExcel(string path)
    {
        using var workbook = OpenWorkbook(path);
        var data = new CouRegistryData();
        var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sheet in workbook.Worksheets)
        {
            var rows = ReadSheet(sheet);
            if (rows.Count < 2) continue;
            AddRows(rows, data, canonical);
        }

        return data;
    }

    private static CouRegistryData LoadCsv(string path)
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

        var data = new CouRegistryData();
        if (rows.Count > 0) AddRows(rows, data, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        return data;
    }

    private static void AddRows(
        List<string[]> rows,
        CouRegistryData data,
        Dictionary<string, string> canonicalOwners)
    {
        var headerRow = -1;
        var containerIndex = -1;
        var ownerIndex = -1;

        for (var i = 0; i < Math.Min(rows.Count, HeaderSearchRows); i++)
        {
            var header = rows[i].Select(value => value.Trim().ToLowerInvariant()).ToList();
            var ci = FindColumn(header, ContainerColumns);
            var oi = FindColumn(header, OwnerColumns);
            if (ci < 0 || oi < 0) continue;
            headerRow = i;
            containerIndex = ci;
            ownerIndex = oi;
            break;
        }

        if (headerRow < 0)
        {
            data.Warnings.Add("шапка с колонками «Контейнер» и «Собственник» не найдена");
            return;
        }

        foreach (var row in rows.Skip(headerRow + 1))
        {
            var container = NormalizeContainer(Get(row, containerIndex));
            if (container.Length == 0 || !ContainerPattern.IsMatch(container)) continue;

            var owner = NormalizeOwner(Get(row, ownerIndex));
            if (owner.Length == 0)
            {
                data.NoOwner.Add(container);
                continue;
            }

            // «Реф партнер» и «Реф Партнер» — один собственник: берём первое написание
            if (!canonicalOwners.TryGetValue(owner, out var canonical))
            {
                canonical = owner;
                canonicalOwners[owner] = owner;
            }

            if (data.Ambiguous.Contains(container)) continue;

            if (data.Owners.TryGetValue(container, out var existing) &&
                !string.Equals(existing, canonical, StringComparison.OrdinalIgnoreCase))
            {
                // Два разных собственника на один контейнер: решаем не сами, а отправляем в проверку.
                data.Owners.Remove(container);
                data.Ambiguous.Add(container);
                continue;
            }

            data.Owners[container] = canonical;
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
