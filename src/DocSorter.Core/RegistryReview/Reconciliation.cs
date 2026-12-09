using System.IO;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DocSorter.Core.RegistryReview;

internal sealed record RegistrySheet(string Name, string Part);
internal sealed record RegistryRow(string Address, string Container, string Deal, string Existing);
internal sealed record Evidence(string Container, string Deal, string Type, string Number, string Source)
{
    public IReadOnlyList<string> CropCandidates { get; init; } = [];
    internal Func<string>? RetryCrop { get; init; }
}
internal sealed record Proposal(RegistryRow? Row, Evidence Evidence, string Status, string Reason)
{
    public IReadOnlyList<RegistryRow> Candidates { get; init; } = [];
    public string? ReadContainer { get; init; }
    public int? FuzzyDistance { get; init; }
    public bool IsDisplayOnly => FuzzyDistance.HasValue && (FuzzyDistance > 1 || Candidates.Count > 1);
}

internal static class Reconciliation
{
    public const string Proposed = "Proposed";
    public const string Review = "Review";
    public const string Ambiguous = "Ambiguous";
    public const string Conflict = "Conflict";
    public const string Unmatched = "Unmatched";
    public const string Unchanged = "Unchanged";
    public const string Duplicate = "Duplicate";

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly Uri WorkbookUri = new("https://workbook.invalid/xl/workbook.xml");
    private static readonly string[] RegistryHeaders = ["Номер контейнера", "Номер сделки", "СМГС / Коносаменты"];

    public static IReadOnlyList<RegistrySheet> ListSheets(string path)
    {
        using var workbook = ZipFile.OpenRead(path);
        return ReadSheets(workbook);
    }

    public static IReadOnlyList<RegistryRow> ReadRegistry(string path, RegistrySheet sheet)
    {
        using var workbook = ZipFile.OpenRead(path);
        if (!ReadSheets(workbook).Contains(sheet))
            throw new InvalidDataException("Выбранный лист отсутствует в книге.");

        var document = Load(workbook, sheet.Part);
        var data = document.Root?.Element(Main + "sheetData") ?? throw new InvalidDataException("Лист не содержит данных.");
        var rows = data.Elements(Main + "row").ToArray();
        var header = rows.SingleOrDefault(row => (string?)row.Attribute("r") == "1")
            ?? throw new InvalidDataException("Не найдена строка заголовков 1.");
        var shared = ReadSharedStrings(workbook);
        var columns = RegistryHeaders.Select(name => FindColumn(header, shared, name)).ToArray();
        var result = new List<RegistryRow>();
        var usedRows = new HashSet<int> { 1 };
        foreach (var row in rows.Where(row => row != header))
        {
            if (!int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                || index is < 2 or > 1048576 || !usedRows.Add(index))
                throw new InvalidDataException("В листе есть неправильный или повторный номер строки.");

            var container = StoredText(FindCell(row, columns[0] + index), shared).Trim();
            if (container.Length == 0)
                continue;

            var deal = StoredText(FindCell(row, columns[1] + index), shared).Trim();
            var address = columns[2] + index;
            var existing = StoredText(FindCell(row, address), shared);
            result.Add(new RegistryRow(address, container, deal, existing));
        }
        return result;
    }

    public static IReadOnlyList<Proposal> Match(IReadOnlyList<RegistryRow> rows, IReadOnlyList<Evidence> evidence)
    {
        var registry = rows.ToLookup(row => NormalizeContainerKey(row.Container), StringComparer.Ordinal);
        var seen = new HashSet<(string Container, string Deal, string Type, string Number)>();
        var result = new List<Proposal>(evidence.Count);
        foreach (var source in evidence)
        {
            var item = source;
            var container = NormalizeContainerKey(item.Container);
            var deal = NormalizeKey(item.Deal);
            if (LooksLikeDate(item.Number))
            {
                result.Add(new Proposal(null, item, Unmatched,
                    "Номер в документе похож на дату — запись отклонена."));
                continue;
            }
            bool MatchesDeal(RegistryRow row) => deal.Length == 0 || NormalizeKey(row.Deal) == deal;
            int? fuzzyDistance = null;
            var readContainer = item.Container;
            var candidates = registry[container].Where(MatchesDeal).ToArray();

            // Если основной OCR не дал валидного контейнера, подставляем кандидата полосы.
            // Без этой ветки документы с пустым readContainer уходили в Unmatched.
            if (candidates.Length == 0 && (container.Length == 0 || !ContainerValidator.IsValid(container))
                && item.CropCandidates.Count > 0)
            {
                var snapped = SnapCrop(item.CropCandidates, registry.Select(group => group.Key));
                if (snapped.Length > 0)
                {
                    var cropDistance = item.CropCandidates.Min(candidate => Levenshtein(candidate, snapped));
                    var snappedRows = registry[snapped].Where(MatchesDeal).ToArray();
                    if (snappedRows.Length > 0)
                    {
                        container = snapped;
                        item = item with { Container = snapped };
                        candidates = snappedRows;
                        fuzzyDistance = cropDistance;
                    }
                }
            }

            if (candidates.Length == 0 && ContainerValidator.IsValid(container) && !registry.Contains(container))
            {
                // Проверенное OCR точное совпадение приоритетнее приблизительной подстановки.
                var recovered = item.RetryCrop?.Invoke() ?? "";
                if (ContainerValidator.IsValid(recovered))
                {
                    var recoveredRows = registry[recovered].Where(MatchesDeal).ToArray();
                    if (recoveredRows.Length > 0)
                    {
                        container = recovered;
                        item = item with { Container = recovered };
                        candidates = recoveredRows;
                    }
                }

                if (candidates.Length == 0)
                {
                    var scored = registry
                        .Where(group => ContainerValidator.IsValid(group.Key) && group.Any(MatchesDeal))
                        .Select(group => (Rows: group, Distance: Levenshtein(container, group.Key)))
                        .Where(match => match.Distance <= 2)
                        .OrderBy(match => match.Distance).Take(2).ToArray();
                    if (scored.Length > 0 && (scored.Length == 1 || scored[0].Distance < scored[1].Distance))
                    {
                        candidates = scored[0].Rows.Where(MatchesDeal).ToArray();
                        fuzzyDistance = scored[0].Distance;
                    }
                }
            }

            if (container.Length > 0 && !seen.Add((container, deal, item.Type, item.Number)))
            {
                result.Add(new Proposal(null, item, Duplicate, "Документ с теми же реквизитами уже обработан."));
                continue;
            }
            if (candidates.Length != 1)
            {
                result.Add(candidates.Length == 0
                    ? new Proposal(null, item, Unmatched, "Совпадение по указанным реквизитам не найдено.")
                    : new Proposal(null, item, Ambiguous, "Найдено несколько строк. Уточните адрес по документу.")
                        { Candidates = candidates, FuzzyDistance = fuzzyDistance, ReadContainer = readContainer });
                continue;
            }
            var row = candidates[0];
            if (fuzzyDistance is int distance)
            {
                var reason = $"Подставлено из реестра по близости (расстояние: {distance}). В книге прочитанного контейнера нет. " +
                    $"Прочитано: {(readContainer.Length == 0 ? "—" : readContainer)}. Предложено: {row.Container}.";
                if (distance > 1) reason += " Только для просмотра. Запись недоступна.";
                else if (!string.IsNullOrWhiteSpace(row.Existing)) reason += " Ячейка уже заполнена.";
                var status = distance > 1 || string.IsNullOrWhiteSpace(row.Existing)
                    ? Review : row.Existing.Trim() == item.Number ? Unchanged : Conflict;
                result.Add(new Proposal(row, item, status, reason)
                    { FuzzyDistance = distance, ReadContainer = readContainer });
                continue;
            }

            // A container match alone is insufficient to identify the shipment, even when only one row is visible.
            if (row.Existing.Trim() == item.Number)
                result.Add(new Proposal(row, item, Unchanged, "Этот номер уже указан в ячейке."));
            else if (!string.IsNullOrWhiteSpace(row.Existing))
                result.Add(new Proposal(row, item, Conflict, "В ячейке уже указано другое значение."));
            else
                result.Add(deal.Length == 0
                    ? new Proposal(row, item, Review, "Совпадает только контейнер. Проверьте принадлежность к сделке.")
                    : new Proposal(row, item, Proposed, "Совпали контейнер и номер сделки. Правка требует подтверждения."));
        }

        // Different documents targeting one shared registry cell cannot independently be approved.
        var claims = result.Select((proposal, index) => (proposal, index))
            .Where(item => item.proposal.Row is not null && !item.proposal.IsDisplayOnly).GroupBy(item => item.proposal.Row!.Address);
        foreach (var group in claims)
        {
            if (group.Select(item => (item.proposal.Evidence.Type, item.proposal.Evidence.Number)).Distinct().Count() == 1)
            {
                var canonical = group.OrderBy(item => item.proposal.FuzzyDistance ?? 0)
                    .ThenBy(item => item.proposal.Status == Proposed ? 0 : 1)
                    .ThenBy(item => item.index).First();
                foreach (var entry in group.Where(item => item.index != canonical.index))
                    result[entry.index] = entry.proposal with
                    {
                        Status = Duplicate,
                        Reason = "Та же правка уже предложена для этой ячейки."
                    };
                continue;
            }
            foreach (var entry in group)
                result[entry.index] = entry.proposal with
                {
                    Status = Conflict,
                    Reason = "Разные документы претендуют на одну ячейку."
                };
        }
        return result;
    }

    private static IReadOnlyList<RegistrySheet> ReadSheets(ZipArchive workbook)
    {
        var definition = Load(workbook, "xl/workbook.xml");
        var relations = Load(workbook, "xl/_rels/workbook.xml.rels").Root?.Elements()
            ?? throw new InvalidDataException("Нет связей листов Excel.");
        var links = relations.Where(item =>
                ((string?)item.Attribute("Type"))?.EndsWith("/worksheet", StringComparison.Ordinal) == true
                && (string?)item.Attribute("TargetMode") != "External")
            .ToDictionary(item => (string)item.Attribute("Id")!, item => (string)item.Attribute("Target")!);
        var sheets = new List<RegistrySheet>();
        foreach (var sheet in definition.Descendants(Main + "sheet"))
        {
            var id = (string?)sheet.Attribute(Relationships + "id");
            if (id is null || !links.TryGetValue(id, out var target))
                continue;

            if (!Uri.TryCreate(WorkbookUri, target, out var uri)
                || uri.Scheme != WorkbookUri.Scheme || uri.Host != WorkbookUri.Host
                || uri.Port != WorkbookUri.Port || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new InvalidDataException("Некорректная ссылка на лист Excel.");
            var part = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
            var name = (string?)sheet.Attribute("name") ?? throw new InvalidDataException("У листа нет имени.");
            sheets.Add(new RegistrySheet(name, part));
        }
        if (sheets.Count == 0)
            throw new InvalidDataException("В книге не найдены листы Excel.");
        return sheets;
    }

    private static string FindColumn(XElement header, string[] shared, string title)
    {
        var matches = header.Elements(Main + "c")
            .Where(cell => NormalizeKey(StoredText(cell, shared)) == NormalizeKey(title)).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException($"На листе требуется ровно один заголовок «{title}» в первой строке.");
        var address = (string?)matches[0].Attribute("r") ?? "";
        if (!Regex.IsMatch(address, @"\A[A-Z]{1,3}1\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException($"У заголовка «{title}» неправильный адрес Excel.");
        return address[..^1];
    }

    private static XElement? FindCell(XElement row, string address) =>
        row.Elements(Main + "c").SingleOrDefault(cell => (string?)cell.Attribute("r") == address);


    private static readonly Dictionary<char, char> Lookalikes = new()
    {
        ['А'] = 'A', ['В'] = 'B', ['С'] = 'C', ['Е'] = 'E', ['Н'] = 'H', ['К'] = 'K',
        ['М'] = 'M', ['О'] = 'O', ['Р'] = 'P', ['Т'] = 'T', ['У'] = 'Y', ['Х'] = 'X',
        ['Ш'] = 'U', ['Щ'] = 'U', ['З'] = '3', ['Б'] = 'B', ['Г'] = 'G', ['Д'] = 'D',
        ['Ж'] = 'J', ['И'] = 'I', ['Й'] = 'I', ['Л'] = 'L', ['П'] = 'P', ['Ф'] = 'F',
        ['Ц'] = 'U', ['Ч'] = '4', ['Ъ'] = 'B', ['Ы'] = 'Y', ['Ь'] = 'B', ['Э'] = 'E',
        ['Ю'] = 'U', ['Я'] = 'R', ['Ё'] = 'E',
    };

    private static string NormalizeContainerKey(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var source in value.Trim().ToUpperInvariant())
        {
            if (char.IsWhiteSpace(source)) continue;
            builder.Append(Lookalikes.TryGetValue(source, out var mapped) ? mapped : source);
        }
        return builder.ToString();
    }

    internal static bool LooksLikeDate(string value)
    {
        var digits = new string(value.Where(char.IsDigit).ToArray());
        if (digits.Length != 8) return false;
        if (!int.TryParse(digits[..2], out var day) || day is < 1 or > 31) return false;
        if (!int.TryParse(digits.Substring(2, 2), out var month) || month is < 1 or > 12) return false;
        var year = digits.Substring(4, 4);
        return year.StartsWith("19") || year.StartsWith("20");
    }

    internal static string SnapCrop(IReadOnlyList<string> candidates, IEnumerable<string> registry)
    {
        if (candidates.Count == 0) return "";

        var ranked = registry.Where(ContainerValidator.IsValid).Distinct(StringComparer.Ordinal)
            .Select(code => (Code: code, Distance: candidates.Min(candidate => Levenshtein(candidate, code))))
            .Where(item => item.Distance <= 2)
            .OrderBy(item => item.Distance).Take(2).ToArray();
        return ranked.Length == 1 || (ranked.Length == 2 && ranked[0].Distance < ranked[1].Distance)
            ? ranked[0].Code
            : "";
    }

    private static int Levenshtein(string left, string right)
    {
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;
        if (Math.Abs(left.Length - right.Length) > 2) return 99;
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var i = 1; i <= left.Length; i++)
        {
            var current = new int[right.Length + 1];
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            previous = current;
        }
        return previous[right.Length];
    }

    private static string NormalizeKey(string value) =>
        Regex.Replace(value.Trim(), @"\s+", " ").ToUpperInvariant();

    private static string[] ReadSharedStrings(ZipArchive workbook) => workbook.GetEntry("xl/sharedStrings.xml") is null
        ? []
        : Load(workbook, "xl/sharedStrings.xml").Root!.Elements(Main + "si").Select(RichText).ToArray();

    private static string RichText(XElement node) => string.Concat(node.Descendants(Main + "t")
        .Where(text => !text.Ancestors(Main + "rPh").Any()).Select(text => text.Value));

    private static string StoredText(XElement? cell, string[] shared)
    {
        if (cell is null)
            return "";
        var value = (string?)cell.Element(Main + "v") ?? "";
        return (string?)cell.Attribute("t") switch
        {
            "inlineStr" => RichText(cell),
            "s" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                && (uint)index < shared.Length => shared[index],
            "s" => throw new InvalidDataException("Повреждён индекс общей строки Excel."),
            "e" => throw new InvalidDataException($"В ячейке {(string?)cell.Attribute("r")} ошибка Excel."),
            _ => value
        };
    }

    private static XDocument Load(ZipArchive workbook, string part)
    {
        var entry = workbook.GetEntry(part) ?? throw new InvalidDataException($"В книге отсутствует часть {part}.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XDocument.Load(reader);
    }
}
