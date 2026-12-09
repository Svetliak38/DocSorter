using System.Text;
using System.Text.RegularExpressions;

namespace DocSorter.Core;

/// <summary>Номер контейнера по ISO 6346: 4 буквы + 7 цифр, последняя — контрольная.</summary>
public static class ContainerValidator
{
    private static readonly int[] LetterValues =
    {
        10, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 23, 24, 25, 26,
        27, 28, 29, 30, 31, 32, 34, 35, 36, 37, 38,
    };

    /// <summary>Похожие символы, которые путает OCR. Ключ — что прочитано, значение — варианты.</summary>
    private static readonly Dictionary<char, char[]> Lookalikes = new()
    {
        ['I'] = new[] { 'L', '1' },
        ['L'] = new[] { 'I', '1' },
        ['1'] = new[] { 'I', 'L' },
        ['0'] = new[] { 'O' },
        ['O'] = new[] { '0' },
        ['5'] = new[] { 'S' },
        ['S'] = new[] { '5' },
        ['8'] = new[] { 'B' },
        ['B'] = new[] { '8' },
        ['2'] = new[] { 'Z' },
        ['Z'] = new[] { '2' },
        ['6'] = new[] { 'G' },
        ['G'] = new[] { '6', 'C' },
        ['C'] = new[] { 'G' },
        ['U'] = new[] { 'V' },
        ['V'] = new[] { 'U' },
        ['D'] = new[] { 'O' },
        ['Q'] = new[] { 'O', '0' },
        ['M'] = new[] { 'N' },
        ['N'] = new[] { 'M' },
    };

    private static readonly Dictionary<char, char> Cyrillic = new()
    {
        ['С'] = 'C', ['А'] = 'A', ['В'] = 'B', ['Е'] = 'E', ['К'] = 'K', ['М'] = 'M',
        ['Н'] = 'H', ['О'] = 'O', ['Р'] = 'P', ['Т'] = 'T', ['Х'] = 'X', ['У'] = 'Y',
        ['І'] = 'I', ['Ї'] = 'I', ['Ј'] = 'J', ['Ѕ'] = 'S', ['И'] = 'U', ['Й'] = 'U',
        ['Г'] = 'G', ['Д'] = 'D', ['Л'] = 'L', ['П'] = 'N', ['Ф'] = 'F', ['Ц'] = 'C',
        ['З'] = '3', ['Ч'] = '4', ['Б'] = 'B', ['Э'] = 'E', ['Ю'] = 'I', ['Я'] = 'R',
        ['Ш'] = 'U', ['Щ'] = 'U', ['Ж'] = 'X', ['Џ'] = 'U', ['Ы'] = 'Y', ['Ъ'] = 'B', ['Ь'] = 'B',
    };

    public static bool IsValid(string code)
    {
        if (code.Length != 11 || !Regex.IsMatch(code, "^[A-Z]{4}[0-9]{7}$")) return false;

        var sum = 0;
        for (var i = 0; i < 10; i++)
        {
            var value = i < 4 ? LetterValues[code[i] - 'A'] : code[i] - '0';
            sum += value * (1 << i);
        }

        return sum % 11 % 10 == code[10] - '0';
    }

    /// <summary>
    /// Сначала имя файла (сканы часто уже названы контейнером), затем текст бланка.
    /// В тексте допускаются пробелы, кириллические похожие буквы и OCR-ошибки:
    /// «ClCU1700643», «СIСИ1700670Р», «CICU 1700643».
    /// </summary>
    /// <summary>Контейнер из имени файла: код может стоять внутри названия.</summary>
    public static string FindInName(string sourcePath)
    {
        var stem = Path.GetFileNameWithoutExtension(sourcePath).ToUpperInvariant();
        foreach (Match match in Regex.Matches(stem, "[A-Z]{4}[0-9]{7}"))
        {
            if (IsValid(match.Value)) return match.Value;
        }

        return "";
    }

    /// <summary>Контейнер только из текста (без имени файла).</summary>
    public static string FindInText(string text)
    {
        var normalized = Normalize(text ?? "");
        var candidates = Candidates(normalized);
        var valid = candidates
            .Where(item => IsValid(item.Code))
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Count)
            .FirstOrDefault();
        if (valid.Code != null) return valid.Code;

        foreach (var item in candidates.OrderByDescending(item => item.Score).ThenByDescending(item => item.Count))
        {
            var fixedCode = Fix(item.Code);
            if (fixedCode != null) return fixedCode;
        }

        // Ни один вариант не прошёл контрольную цифру. Если кандидат стоит рядом
        // с «контейнер/КТК/45G1» (Score >= 2), отдаём его дальше: сверка с реестром
        // по расстоянию Левенштейна решит, настоящий он или мусор.
        var contextual = candidates
            .Where(item => item.Score >= 2)
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Count)
            .FirstOrDefault();
        if (contextual.Code != null) return contextual.Code;

        return "";
    }

    public static string Find(string text, string sourcePath)
    {
        var fromText = FindInText(text);
        if (fromText.Length > 0) return fromText;

        // Имя файла — только если в тексте контейнера нет: иначе имя подменяло бы
        // настоящий контейнер документа и уводило файл чужому собственнику.
        var stem = Path.GetFileNameWithoutExtension(sourcePath).ToUpperInvariant();
        // Код может стоять внутри названия («042 СМГС 37929809 — CICU1753915»),
        // а не быть всем именем целиком.
        foreach (Match match in Regex.Matches(stem, "[A-Z]{4}[0-9]{7}"))
        {
            if (IsValid(match.Value)) return match.Value;
        }

        return "";
    }

    internal static (string Code, string[] Candidates) ParseCrop(string raw)
    {
        var text = Normalize(raw);
        // OCR иногда вставляет пробел внутрь номера: «CICUI 824670P».
        // Разбираем и обычный текст, и вариант без пробелов между буквами/цифрами.
        var compact = Regex.Replace(text, @"(?<=[A-Z0-9])\s+(?=[A-Z0-9])", "");
        var variants = compact == text ? new[] { text } : new[] { text, compact };
        var anchored = variants
            .SelectMany(variant => Regex.Matches(variant,
                @"(?<![A-Z0-9])([A-Z0-9]{9,14})\s*[-–—.•]\s*\d{2}\s*[G6]\s*\d"))
            .SelectMany(match => CropWindows(match.Groups[1].Value)).Distinct().ToArray();
        var tokens = variants
            .SelectMany(variant => Regex.Matches(variant, @"(?<![A-Z0-9])[A-Z0-9]{10,14}(?![A-Z0-9])"))
            .SelectMany(match => CropWindows(match.Value)).Distinct().ToArray();
        foreach (var candidates in new[] { anchored, tokens })
        {
            var valid = candidates.Where(IsValid).Take(2).ToArray();
            if (valid.Length > 1) return ("", []);
            if (valid.Length == 1) return (valid[0], []);
        }
        return ("", anchored.Length > 0 ? anchored : tokens);
    }

    private static IEnumerable<string> CropWindows(string token)
    {
        if (token.EndsWith('P')) token = token[..^1];
        if (token.Length <= 11)
        {
            if (token.Length >= 9 && token.Any(char.IsAsciiLetter) && token.Count(char.IsAsciiDigit) >= 5)
                yield return token;
            yield break;
        }

        for (var start = 0; start + 11 <= token.Length; start++)
        {
            var window = token.Substring(start, 11);
            if (window.Any(char.IsAsciiLetter) && window.Count(char.IsAsciiDigit) >= 5)
                yield return window;
        }
    }


    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var raw in text.ToUpperInvariant())
            builder.Append(Cyrillic.TryGetValue(raw, out var latin) ? latin : raw);
        return builder.ToString();
    }

    private static List<(string Code, int Score, int Count)> Candidates(string text)
    {
        var result = new Dictionary<string, (int Score, int Count)>(StringComparer.Ordinal);

        foreach (Match match in Regex.Matches(text, @"(?<![A-Z0-9])([A-Z0-9]{4})[\s\-]?([0-9OISBZ]{3})[\s\-]?([0-9OISBZ]{4})(?![0-9])"))
        {
            var letters = FixLetters(match.Groups[1].Value);
            var digits = FixDigits(match.Groups[2].Value + match.Groups[3].Value);
            if (letters.Length != 4 || digits.Length != 7) continue;

            var code = letters + digits;
            var tailStart = Math.Min(text.Length, match.Index + match.Length);
            var tail = text.Substring(tailStart, Math.Min(6, text.Length - tailStart));
            var before = text.Substring(Math.Max(0, match.Index - 40), Math.Min(40, match.Index));

            var score = 0;
            if (Regex.IsMatch(tail, @"^\s*P?\s*[-\u2013]\s*45")) score += 5;
            if (Regex.IsMatch(before, @"КОНТЕЙНЕР|КТК|CONTAINER")) score += 2;

            if (result.TryGetValue(code, out var current))
                result[code] = (Math.Max(current.Score, score), current.Count + 1);
            else
                result[code] = (score, 1);
        }

        return result.Select(pair => (pair.Key, pair.Value.Score, pair.Value.Count)).ToList();
    }

    /// <summary>Подбирает валидный код, исправляя до двух похожих символов.</summary>
    private static string? Fix(string code)
    {
        if (IsValid(code)) return code;

        var chars = code.ToCharArray();
        for (var first = 0; first < chars.Length; first++)
        {
            if (!Lookalikes.TryGetValue(chars[first], out var firstOptions)) continue;
            var originalFirst = chars[first];

            foreach (var firstOption in firstOptions)
            {
                chars[first] = firstOption;
                if (IsValid(new string(chars))) return new string(chars);

                for (var second = first + 1; second < chars.Length; second++)
                {
                    if (!Lookalikes.TryGetValue(chars[second], out var secondOptions)) continue;
                    var originalSecond = chars[second];

                    foreach (var secondOption in secondOptions)
                    {
                        chars[second] = secondOption;
                        if (IsValid(new string(chars))) return new string(chars);
                        chars[second] = originalSecond;
                    }
                }

                chars[first] = originalFirst;
            }
        }

        return null;
    }

    private static string FixLetters(string value)
    {
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                '0' => 'O',
                '1' => 'I',
                '5' => 'S',
                '8' => 'B',
                '2' => 'Z',
                _ => chars[i],
            };
        }

        return new string(chars);
    }

    private static string FixDigits(string value) =>
        value.Replace('O', '0').Replace('I', '1').Replace('S', '5').Replace('B', '8').Replace('Z', '2');
}
