using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DocSorter.Core.RegistryReview;

internal static class SessionExport
{
    public static string Fingerprint(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static string Save(string source, string expectedFingerprint, string parent,
        RegistrySheet sheet, IReadOnlyList<CellEdit> edits)
    {
        if (edits.Count == 0)
            throw new InvalidOperationException("Подтверди хотя бы одну правку.");
        if (edits.Select(edit => edit.Address).Distinct(StringComparer.OrdinalIgnoreCase).Count() != edits.Count)
            throw new InvalidOperationException("Для одной ячейки подтверждено несколько правок.");
        if (!string.Equals(Fingerprint(source), expectedFingerprint, StringComparison.Ordinal))
            throw new InvalidOperationException("Реестр изменился после сверки. Запусти сверку ещё раз.");

        var root = Path.GetFullPath(parent);
        var token = Guid.NewGuid().ToString("N");
        var staging = Path.Combine(root, ".registry-" + token);
        var destination = Path.Combine(root, $"Сверка-{DateTime.Now:yyyyMMdd-HHmmss}-{token[..8]}");
        Directory.CreateDirectory(staging);
        var workbook = Path.Combine(staging, "Реестр.xlsx");
        var journal = Path.Combine(staging, "Журнал.json");
        try
        {
            WorkbookExport.Write(source, workbook, sheet.Part, edits);
            if (!string.Equals(Fingerprint(source), expectedFingerprint, StringComparison.Ordinal))
                throw new InvalidOperationException("Реестр изменился во время экспорта. Запусти сверку ещё раз.");

            using (var stream = new FileStream(journal, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, new
                {
                    CreatedUtc = DateTimeOffset.UtcNow,
                    SourceFile = Path.GetFileName(source),
                    SourceSha256 = expectedFingerprint,
                    Sheet = sheet.Name,
                    Changes = edits
                }, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
                        System.Text.Unicode.UnicodeRanges.BasicLatin, System.Text.Unicode.UnicodeRanges.Cyrillic)
                });
            Directory.Move(staging, destination);
            return destination;
        }
        catch
        {
            TryRemove(staging, workbook, journal);
            throw;
        }
    }

    private static void TryRemove(string staging, string workbook, string journal)
    {
        try
        {
            File.Delete(workbook);
            File.Delete(journal);
            Directory.Delete(staging);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
