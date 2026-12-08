using System.Text;

namespace DocSorter.Core;

/// <summary>Подтверждение КТК оператором после сверки со сканом.</summary>
public sealed record ContainerConfirmation(
    string FileName,
    string Sha256,
    int Page,
    string Container,
    string ConfirmedBy,
    string ConfirmedAt);

/// <summary>
/// Файл подтверждений: CSV с разделителем «;» и кавычками как в RFC 4180.
/// Колонки: имя файла; SHA-256; страница; КТК; кто подтвердил; когда.
/// Ключ — хэш файла и номер страницы: переименование не мешает,
/// замена файла по тому же пути отменяет подтверждение.
/// </summary>
public static class ContainerConfirmations
{
    public static readonly string[] Header =
    {
        "filename", "sha256", "page", "container", "confirmed_by", "confirmed_at"
    };

    public static string HeaderLine => string.Join(';', Header);

    public static List<ContainerConfirmation> Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Файл подтверждений не найден", path);

        var lines = File.ReadAllLines(path, Encoding.UTF8);
        if (lines.Length == 0) return new List<ContainerConfirmation>();

        var header = ParseLine(lines[0].TrimStart('\uFEFF'), 1)
            .Select(item => item.Trim().ToLowerInvariant())
            .ToList();
        if (!header.SequenceEqual(Header))
        {
            throw new InvalidDataException(
                $"Файл подтверждений: ожидается шапка «{HeaderLine}», получено «{lines[0]}»");
        }

        var result = new List<ContainerConfirmation>();
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#')) continue;

            var parts = ParseLine(line, i + 1);
            if (parts.Count != Header.Length)
            {
                throw new InvalidDataException(
                    $"Файл подтверждений, строка {i + 1}: ожидалось {Header.Length} колонок, " +
                    $"найдено {parts.Count}. Проверьте разделитель «;» и кавычки.");
            }

            var pageText = parts[2].Trim();
            if (!int.TryParse(pageText, out var page) || page < 1)
            {
                throw new InvalidDataException(
                    $"Файл подтверждений, строка {i + 1}: номер страницы «{pageText}» не число");
            }

            var container = parts[3].Trim().ToUpperInvariant();
            // Пустой КТК — заготовка оператора, такая строка ещё не подтверждение.
            if (container.Length == 0) continue;

            result.Add(new ContainerConfirmation(
                parts[0].Trim(),
                parts[1].Trim().ToLowerInvariant(),
                page,
                container,
                parts[4].Trim(),
                parts[5].Trim()));
        }

        return result;
    }

    /// <summary>Все подтверждения для файла и страницы: их может быть несколько.</summary>
    public static List<ContainerConfirmation> FindAll(
        IReadOnlyList<ContainerConfirmation> confirmations, string sha256, int page)
    {
        return confirmations
            .Where(item => item.Page == page &&
                           string.Equals(item.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Разбор строки CSV: кавычки, удвоенные кавычки внутри, разделитель «;».</summary>
    public static List<string> ParseLine(string line, int lineNumber = 0)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var quoted = false;

        for (var i = 0; i < line.Length; i++)
        {
            var symbol = line[i];
            if (quoted)
            {
                if (symbol == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    current.Append(symbol);
                }

                continue;
            }

            if (symbol == '"')
            {
                quoted = true;
            }
            else if (symbol == ';')
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(symbol);
            }
        }

        if (quoted && lineNumber > 0)
            throw new InvalidDataException($"Файл подтверждений, строка {lineNumber}: незакрытая кавычка");

        result.Add(current.ToString());
        return result;
    }
}
