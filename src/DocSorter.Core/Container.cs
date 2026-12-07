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
    /// </summary>
    public static string Find(string text, string sourcePath)
    {
        var stem = Path.GetFileNameWithoutExtension(sourcePath).ToUpperInvariant();
        if (Regex.IsMatch(stem, "^[A-Z]{4}[0-9]{7}$") && IsValid(stem)) return stem;

        var upper = (text ?? "").ToUpperInvariant();

        // «CICU1702184P - 45G1» — контейнер в поле 22, самый надёжный признак
        var inField = Regex.Matches(upper, @"(?<![A-Z0-9])([A-Z]{4}[0-9]{7})(?=\s*P?\s*[-–]\s*45)")
            .Select(match => match.Groups[1].Value)
            .FirstOrDefault(IsValid);
        if (inField != null) return inField;

        // любой валидный контейнер, но не часть длинного номера (CRIMT...)
        var candidates = Regex.Matches(upper, @"(?<![A-Z0-9])([A-Z]{4}[0-9]{7})(?![0-9])")
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .ToList();

        var valid = candidates.FirstOrDefault(IsValid);
        if (valid != null) return valid;

        return candidates.FirstOrDefault() ?? "";
    }
}
