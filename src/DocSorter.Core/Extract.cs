using System.Globalization;
using System.Text.RegularExpressions;

namespace DocSorter.Core;

/// <summary>Проверка ИНН по контрольной сумме (10 и 12 цифр).</summary>
public static class InnValidator
{
    private static readonly int[] W10 = { 2, 4, 10, 3, 5, 9, 4, 6, 8 };
    private static readonly int[] W11 = { 7, 2, 4, 10, 3, 5, 9, 4, 6, 8 };
    private static readonly int[] W12 = { 3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8 };

    public static bool IsValid(string inn)
    {
        if (string.IsNullOrEmpty(inn) || !inn.All(char.IsDigit)) return false;
        var d = inn.Select(c => c - '0').ToArray();

        if (inn.Length == 10)
            return Check(d, W10, 9) == d[9];

        if (inn.Length == 12)
            return Check(d, W11, 10) == d[10] && Check(d, W12, 11) == d[11];

        return false;
    }

    private static int Check(int[] digits, int[] weights, int length)
    {
        var sum = 0;
        for (var i = 0; i < length; i++) sum += digits[i] * weights[i];
        return sum % 11 % 10;
    }

    public static string Find(string text, string sellerInn)
    {
        var candidates = new List<(bool IsTen, int Distance, string Value)>();
        foreach (Match match in Regex.Matches(text, @"\b(\d{10,12})\b"))
        {
            var value = match.Groups[1].Value;
            if (!IsValid(value) || value == sellerInn) continue;
            candidates.Add((value.Length != 12, DistanceToKeyword(text, match.Index), value));
        }

        return candidates.Count == 0 ? "" : candidates.OrderBy(c => c.IsTen).ThenBy(c => c.Distance)
            .First().Value;
    }

    private static int DistanceToKeyword(string text, int position)
    {
        var low = text.ToLowerInvariant();
        var best = 10_000;
        foreach (var keyword in new[] { "инн", "заказчик", "покупатель" })
        {
            var start = Math.Max(0, position - 300);
            var index = low.LastIndexOf(keyword, Math.Min(position, low.Length - 1),
                Math.Min(position, position - start) + 1, StringComparison.Ordinal);
            if (index >= 0) best = Math.Min(best, position - index);
        }

        return best;
    }
}

/// <summary>Даты в форматах 07.12.2026 и «7 декабря 2026 г.».</summary>
public static class Dates
{
    private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["января"] = 1, ["февраля"] = 2, ["марта"] = 3, ["апреля"] = 4, ["мая"] = 5, ["июня"] = 6,
        ["июля"] = 7, ["августа"] = 8, ["сентября"] = 9, ["октября"] = 10, ["ноября"] = 11, ["декабря"] = 12,
    };

    public const string Pattern = @"(\d{1,2}\s+[а-яё]+\s+\d{4}\s*г?\.?|\d{1,2}\.\d{2}\.\d{2,4})";

    public static string Normalize(string raw)
    {
        var value = raw.Trim().ToLowerInvariant().Replace("г.", "").Replace("г", "").Trim(' ', '.', ',');
        var numeric = Regex.Match(value, @"^(\d{1,2})\.(\d{1,2})\.(\d{2,4})$");
        if (numeric.Success)
        {
            var day = int.Parse(numeric.Groups[1].Value);
            var month = int.Parse(numeric.Groups[2].Value);
            var year = numeric.Groups[3].Value;
            if (year.Length == 2) year = "20" + year;
            return $"{day:00}.{month:00}.{year}";
        }

        var words = Regex.Match(value, @"^(\d{1,2})\s+([а-яё]+)\s+(\d{4})$");
        if (words.Success && Months.TryGetValue(words.Groups[2].Value, out var monthNumber))
            return $"{int.Parse(words.Groups[1].Value):00}.{monthNumber:00}.{words.Groups[3].Value}";

        return "";
    }
}

/// <summary>Извлечение и валидация полей документа.</summary>
public static class FieldExtractor
{
    private static readonly Dictionary<string, string[]> TitleKeywords = new()
    {
        ["act"] = new[] { "акт" },
        ["invoice"] = new[] { "счёт-фактура", "счет-фактура", "сч-фактура" },
        ["smgs"] = new[] { "накладная", "смгс" },
    };

    private static readonly string[] JunkWords =
    {
        "код", "инн", "кпп", "адрес", "валюта", "наименование", "покупатель",
        "заказчик", "грузоотправитель", "отправитель", "плательщик", "получатель", "подпись",
        "лп", "таможенного", "таможенный", "инспектор", "инспектора", "штемпель",
    };

    private static readonly Regex NamePattern =
        new(@"([А-ЯЁ][а-яё\-]+\s+[А-ЯЁ][а-яё\-]+\s+[А-ЯЁ][а-яё\-]+)", RegexOptions.Compiled);

    private static readonly Dictionary<string, int> MaxNumberLength = new()
    {
        ["act"] = 6, ["invoice"] = 9, ["smgs"] = 8,
    };

    public static DocumentItem Extract(DocumentItem document, RulesConfig rules)
    {
        var text = document.Text;
        rules.Types.TryGetValue(document.Type, out var typeRule);
        var sellerInn = rules.SellerInn;

        var inn = InnValidator.Find(text, sellerInn);
        var customer = FindCustomer(text, typeRule, inn);
        // Номер вагона исключается из кандидатов ДО выбора номера отправки:
        // если первым попался он, поиск продолжается, а не обрывается.
        var wagon = FindWagon(text);
        var excluded = new List<string>();
        if (wagon.Length > 0) excluded.Add(wagon);
        // Коды груза тоже восьмизначные и не должны становиться номером отправки.
        foreach (var label in new[] { "ГНГ", "ЕТСНГ" })
        {
            foreach (Match code in Regex.Matches(text, label + @"\s*№?\s*(\d{6,8})",
                         RegexOptions.IgnoreCase))
            {
                excluded.Add(code.Groups[1].Value);
            }
        }

        Func<string, bool>? accept = document.Type == "smgs"
            ? digits => digits.Length != 8 ||
                        (digits[0] != '0' && InDispatchZone(document, digits))
            : null;
        var number = FindNumber(text, document.Type, typeRule,
            document.Type == "smgs" && excluded.Count > 0 ? excluded : null, accept);
        var date = FindDate(text, document.Type, typeRule);

        document.Fields["inn"] = inn;
        document.Fields["customer"] = customer;
        document.Fields["number"] = number;
        document.Fields["date"] = date;
        document.Fields["amount"] = FindAmount(text);
        document.Fields["wagon"] = wagon;
        var sourcePath = document.Pages.Count > 0 ? document.Pages[0].SourcePath : "";
        var overrideCode = document.Pages.Count > 0 ? document.Pages[0].ContainerOverride : "";
        var nameCode = ContainerValidator.FindInName(sourcePath);
        var textCode = ContainerValidator.FindInText(text);

        // Подтверждение принадлежности: текст документа, затем повторный OCR.
        var useTextCode = ContainerValidator.IsValid(textCode) || overrideCode.Length == 0;
        var confirmedCode = useTextCode ? textCode : overrideCode;
        var containerSource = useTextCode && textCode.Length > 0 ? "текст" : overrideCode.Length > 0 ? "повторный OCR" : "";

        string? containerConflict = null;
        string container;

        if (confirmedCode.Length > 0 && nameCode.Length > 0 &&
            !string.Equals(confirmedCode, nameCode, StringComparison.OrdinalIgnoreCase))
        {
            // Коды расходятся: КТК не подтверждён. Оба значения — в причину,
            // собственник не назначается, PDF идёт в папку проверки.
            container = "";
            containerSource = "";
            containerConflict = $"КТК не подтверждён: по документу {confirmedCode}, в имени {nameCode}";
            document.Fields["container_candidates"] = $"по документу {confirmedCode}, в имени {nameCode}";
        }
        else if (confirmedCode.Length > 0)
        {
            container = confirmedCode;
        }
        else
        {
            // В тексте номера нет — берём единственный валидный из имени как запасной.
            container = nameCode;
            containerSource = nameCode.Length > 0 ? "имя файла" : "";
        }

        document.Fields["container"] = container;
        document.Fields["container_source"] = containerSource;
        document.Fields["title"] = typeRule?.Title ?? document.Type;
        document.Fields["contract"] = FindContract(text);
        document.Fields["realization"] = FindRealization(text);

        document.Issues.Clear();
        if (containerConflict != null) document.Issues.Add(containerConflict);
        if (document.Type == "unknown") document.Issues.Add("тип документа не определён");
        if (number.Length == 0) document.Issues.Add("номер не найден");
        if (document.Type is "smgs" or "konosament" && document.Fields["container"].Length == 0 &&
            containerConflict == null)
            document.Issues.Add("контейнер не найден");
        if (rules.Grouping.Pairs.Contains(document.Type) && customer.Length == 0)
            document.Issues.Add("заказчик не найден");
        if (rules.Grouping.Pairs.Contains(document.Type) && inn.Length == 0)
            document.Issues.Add("ИНН не найден или не прошёл проверку");
        if (document.Type == "act" && number.Length is > 0 and < 6)
            document.Issues.Add("номер распознан неуверенно");

        return document;
    }

    public static string TitleBlock(string text, string docType)
    {
        var keywords = TitleKeywords.TryGetValue(docType, out var words) ? words : Array.Empty<string>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var low = lines[i].ToLowerInvariant();
            if (keywords.Any(low.Contains))
                return string.Join(" ", lines.Skip(i).Take(3));
        }

        return string.Join(" ", lines.Take(6));
    }

    private static string NormalizeOcr(string text)
    {
        // Тире к дефису: иначе специализированная маска счёта-фактуры не срабатывает.
        text = text.Replace("\u2013", "-").Replace("\u2014", "-")
                   .Replace("\u2010", "-").Replace("\u2011", "-");
        text = Regex.Replace(text, @"(?<![\w])0т(?![\w])", "от");
        text = Regex.Replace(text, @"(?<![\w])0Т(?![\w])", "От");
        text = Regex.Replace(text, @"(?<=\d)\s*[0ОOо]\s*[тТ](?=\s|\d|$)", " от");
        return text;
    }

    private static string ToDigits(string token)
    {
        var normalized = token
            .Replace('О', '0').Replace('о', '0')
            .Replace('O', '0').Replace('o', '0')
            .Replace('З', '3').Replace('з', '3');
        return new string(normalized.Where(char.IsDigit).ToArray());
    }

    /// <summary>
    /// Цифры номера из захваченного куска. Останавливается на слове без цифр:
    /// «123 от» даёт 123, а не 1230 из «о», принятой за ноль.
    /// Ведущие нули сохраняются.
    /// </summary>
    private static string NumberDigits(string captured)
    {
        var tokens = Regex.Split(captured.Trim(), @"\s+").Where(t => t.Length > 0).ToArray();
        var digits = new System.Text.StringBuilder();

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var hasDigit = token.Any(char.IsDigit);
            var cleaned = ToDigits(token);
            if (cleaned.Length == 0) break;

            // Одиночная «о»/«О» без настоящих цифр в конце захвата — обрывок слова «от»,
            // а не ноль: шаблон не может захватить «т», и номер превращался в 1230.
            // Другие одиночные OCR-цифры («12 З») остаются: это законный разряд.
            var danglingO = token.Length == 1 && (token[0] == 'о' || token[0] == 'О');
            if (!hasDigit && i == tokens.Length - 1 && danglingO) break;

            digits.Append(cleaned);

            // Посторонняя буква внутри токена — конец номера (даже если цифры в нём были).
            var foreign = token.Any(c => !char.IsDigit(c) && "ОоЗзOo".IndexOf(c) < 0);
            if (foreign) break;
        }

        return digits.ToString();
    }

    public static string FindNumber(string text, string docType, DocTypeRule? rule,
        IReadOnlyCollection<string>? exclude = null, Func<string, bool>? accept = null)
    {
        text = NormalizeOcr(text);
        // В СМГС может быть номер декларации: код таможни / дата / порядковый номер.
        if (docType == "smgs")
            text = Regex.Replace(text, @"(?<![0-9])[0-9]{8}[^\S\r\n]*/[^\S\r\n]*[0-9]{6}[^\S\r\n]*/[^\S\r\n]*[0-9]{7}(?![0-9])", " ");
        var block = docType.Length > 0 ? TitleBlock(text, docType) : text[..Math.Min(400, text.Length)];
        bool Blocked(string digits) => exclude != null && exclude.Contains(digits);
        bool Acceptable(string raw, string digits) =>
            digits.Length >= 3 && matchHasDigit(raw) && !Blocked(digits) && (accept == null || accept(digits));

        if (rule != null)
        {
            foreach (var pattern in rule.Number)
            {
                foreach (var source in new[] { block, text })
                {
                    foreach (var match in SafeMatches(pattern, source))
                    {
                        var raw = match.Groups[1].Value;
                        var clamped = Clamp(NumberDigits(raw), docType);
                        if (!Acceptable(raw, clamped)) continue;
                        return clamped;
                    }
                }
            }
        }

        foreach (var source in new[] { block, text })
        {
            foreach (Match match in Regex.Matches(source, @"[А-ЯЁA-Z]{1,8}\s*[-–—]\s*([0-9ООЗ](?:[0-9ООЗ\s]{2,11}))"))
            {
                var raw = match.Groups[1].Value;
                var clamped = Clamp(NumberDigits(raw), docType);
                if (Acceptable(raw, clamped)) return clamped;
            }
        }

        foreach (Match match in Regex.Matches(block, @"(?:№|N\s?[0-9QqGgОо])\s*([0-9ООЗ](?:[0-9ООЗ\s]{2,11}))"))
        {
            var raw = match.Groups[1].Value;
            var clamped = Clamp(NumberDigits(raw), docType);
            if (Acceptable(raw, clamped)) return clamped;
        }

        return "";

        // Захват из одних букв (например, «ООО») номером не считается:
        // нужна хотя бы одна настоящая цифра в исходном токене.
        static bool matchHasDigit(string raw) => raw.Any(char.IsDigit);
    }

    private static string Clamp(string digits, string docType) =>
        MaxNumberLength.TryGetValue(docType, out var limit) && digits.Length > limit
            ? digits[..limit] : digits;

    /// <summary>Все ссылки «к акту № ...» в тексте: номера без ведущих нулей.</summary>
    public static List<string> FindReferences(string text)
    {
        var result = new List<string>();
        foreach (Match match in Regex.Matches(text,
                     @"(?<![а-яё])акт[^\n]{0,40}?№\s*([0-9]{3,10})", RegexOptions.IgnoreCase))
        {
            result.Add(match.Groups[1].Value.TrimStart('0'));
        }

        return result.Distinct().ToList();
    }

    /// <summary>Номер реализации — общий номер сделки на акте и счёте-фактуре.</summary>
    public static string FindRealization(string text)
    {
        var match = Regex.Match(text,
            @"реализаци[а-яё]*\s*(?:№|N|номер)\s*№?\s*([A-Za-zА-Яа-я0-9][A-Za-zА-Яа-я0-9\-\/]{0,19})",
            RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim(' ', '.', ',', '-', '/') : "";
    }

    /// <summary>Общий реквизит сделки: номер договора/контракта, если он есть в тексте.</summary>
    public static string FindContract(string text)
    {
        var match = Regex.Match(text,
            @"(?:договор|контракт)[^\n]{0,60}?№\s*([A-Za-zА-Яа-я0-9][A-Za-zА-Яа-я0-9\-\/]{0,19})",
            RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim(' ', '.', ',', '-', '/') : "";
    }

    public static string FindDate(string text, string docType, DocTypeRule? rule)
    {
        var block = docType.Length > 0 ? TitleBlock(text, docType) : text[..Math.Min(400, text.Length)];
        var match = Regex.Match(block, @"от\s+" + Dates.Pattern, RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var value = Dates.Normalize(match.Groups[1].Value);
            if (value.Length > 0) return value;
        }

        foreach (var pattern in rule?.Date ?? new List<string>())
        {
            var m = SafeMatch(pattern, text);
            if (m == null) continue;
            var value = Dates.Normalize(m.Groups[1].Value);
            if (value.Length > 0) return value;
        }

        return "";
    }

    public static string FindCustomer(string text, DocTypeRule? rule, string inn)
    {
        foreach (var pattern in rule?.Customer ?? new List<string>())
        {
            var match = SafeMatch(pattern, text);
            if (match == null) continue;
            var name = CleanName(match.Groups[1].Value);
            if (name.Length > 0) return name;
        }

        var byKeyword = Regex.Match(text, @"(?:заказчик|покупатель)\s*:?", RegexOptions.IgnoreCase);
        if (byKeyword.Success)
        {
            var tail = text[(byKeyword.Index + byKeyword.Length)..];
            tail = tail[..Math.Min(220, tail.Length)];
            var innIndex = Regex.Match(tail, @"\bинн\b", RegexOptions.IgnoreCase);
            var raw = innIndex.Success ? tail[..innIndex.Index] : tail[..Math.Min(120, tail.Length)];
            var org = Regex.Replace(raw, @"\s+", " ").Trim(' ', '.', ',', ':', ';', '-');
            org = Regex.Replace(org, @"\s+л[/\s]*с.*$", "", RegexOptions.IgnoreCase);
            org = Regex.Replace(org, @"\s+лицевой\s+сч[её]т.*$", "", RegexOptions.IgnoreCase);
            var low = org.ToLowerInvariant();
            if (org.Length is >= 4 and <= 120 &&
                !new[] { "адрес", "валюта", "кпп", "наименование", "основание" }.Any(low.Contains))
                return org[..Math.Min(100, org.Length)];
        }

        var position = inn.Length > 0 ? text.IndexOf(inn, StringComparison.Ordinal) : -1;
        var window = position >= 0
            ? text[Math.Max(0, position - 400)..Math.Min(text.Length, position + 400)]
            : text;

        foreach (Match match in NamePattern.Matches(window))
        {
            var name = CleanName(match.Groups[1].Value);
            if (name.Length > 0) return name;
        }

        return "";
    }

    public static string CleanName(string raw)
    {
        var name = Regex.Replace(raw ?? "", @"\s+", " ").Trim(' ', '.', ',', ':', ';', '-');
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 0 && JunkWords.Contains(words[0].ToLowerInvariant())) words.RemoveAt(0);
        if (words.Count is < 2 or > 4) return "";
        return string.Join(" ", words);
    }

    /// <summary>Число стоит в зоне поля 29 (правый верх бланка СМГС).</summary>
    private static bool InDispatchZone(DocumentItem document, string number)
    {
        var digits = new string(number.Where(char.IsDigit).ToArray());
        var found = false;

        foreach (var page in document.Pages)
        {
            if (page.Words.Count == 0 || page.ImageWidth <= 0 || page.ImageHeight <= 0) continue;
            foreach (var word in page.Words)
            {
                var wordDigits = new string(word.Text.Where(char.IsDigit).ToArray());
                if (!wordDigits.Contains(digits)) continue;

                found = true;
                var centerX = (word.X + word.Width / 2) / page.ImageWidth;
                var centerY = (word.Y + word.Height / 2) / page.ImageHeight;
                if (centerX >= 0.6 && centerY <= 0.22) return true;
            }
        }

        // Слово не найдено (номер разбит или текст из слоя) — координат нет, не мешаем.
        return !found;
    }

    /// <summary>Номер вагона: 8 цифр рядом со словом «вагон».</summary>
    public static string FindWagon(string text)
    {
        var match = Regex.Match(text, @"вагон\w*[^\d]{0,14}(\d{8})", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : "";
    }

    private static string FindAmount(string text)
    {
        var match = Regex.Match(text, @"Итого\s*:?\s*([\d\s]{3,15}[.,]\d{2})", RegexOptions.IgnoreCase);
        return match.Success
            ? Regex.Replace(match.Groups[1].Value, @"\s+", "").Replace('.', ',')
            : "";
    }

    private static IEnumerable<Match> SafeMatches(string pattern, string text)
    {
        MatchCollection matches;
        try
        {
            matches = Regex.Matches(text, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            yield break;
        }

        foreach (Match match in matches) yield return match;
    }

    private static Match? SafeMatch(string pattern, string text)
    {
        try
        {
            return Regex.Match(text, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            return null;
        }
    }
}
