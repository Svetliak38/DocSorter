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
/// Файл подтверждений: CSV с разделителем «;».
/// Колонки: имя файла; SHA-256; страница; КТК; кто подтвердил; когда.
/// Ключ — хэш файла и номер страницы: переименование не мешает,
/// замена файла по тому же пути отменяет подтверждение.
/// </summary>
public static class ContainerConfirmations
{
    public const string Header = "filename;sha256;page;container;confirmed_by;confirmed_at";

    public static List<ContainerConfirmation> Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Файл подтверждений не найден", path);

        var result = new List<ContainerConfirmation>();
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        if (lines.Length == 0) return result;

        var header = lines[0].TrimStart('\uFEFF').Trim();
        if (!header.StartsWith("filename;", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "Файл подтверждений: ожидается шапка " + Header + ", получено: " + header);

        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var parts = line.Split(';');
            if (parts.Length < 6) continue;

            var pageText = parts[2].Trim();
            if (!int.TryParse(pageText, out var page) || page < 1) continue;

            var container = parts[3].Trim().ToUpperInvariant();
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

    public static ContainerConfirmation? Find(
        IReadOnlyList<ContainerConfirmation> confirmations, string sha256, int page)
    {
        foreach (var item in confirmations)
        {
            if (item.Page == page &&
                string.Equals(item.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return null;
    }
}
