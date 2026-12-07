using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// «Не потерять ни одного файла» (KPI ТЗ): файл, из которого не собрался документ,
/// остаётся в манифесте, в очереди проверки и в errors.log.
/// Дефект найден ревью 08.12.2026 (Pipeline.cs:514-520, Output.cs).
/// </summary>
public class ManifestTests
{
    private static ResultItem LostFile() => new()
    {
        Group = new DocumentGroup { Key = "" },
        FileName = "broken.pdf",
        Status = ItemStatus.Error,
        Note = "encrypted",
    };

    private static string TempFile(string name) =>
        Path.Combine(Path.GetTempPath(), $"docsorter-{name}-{Guid.NewGuid():N}");

    [Fact]
    public void File_without_document_stays_in_manifest()
    {
        var path = TempFile("manifest.csv");
        try
        {
            ManifestWriter.WriteManifest(path, new[] { LostFile() });
            var lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.Contains("broken.pdf", lines[1]);
            Assert.Contains("Error", lines[1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void File_without_document_goes_to_review_queue()
    {
        var path = TempFile("review.csv");
        try
        {
            ManifestWriter.WriteReview(path, new[] { LostFile() });
            Assert.Contains(File.ReadAllLines(path), line => line.Contains("broken.pdf"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Errors_are_written_to_log()
    {
        var path = TempFile("errors.log");
        try
        {
            ManifestWriter.WriteErrors(path, new[] { "broken.pdf: encrypted" });
            Assert.True(File.Exists(path));
            Assert.Contains("broken.pdf", File.ReadAllText(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void File_name_with_semicolon_is_quoted()
    {
        var doc = new DocumentItem { DocId = "D1", Type = "act" };
        doc.Fields["number"] = "1";
        var group = new DocumentGroup { Key = "k" };
        group.Docs.Add(doc);
        var item = new ResultItem { Group = group, FileName = "акт;1.pdf", Status = ItemStatus.Ok };

        var path = TempFile("manifest.csv");
        try
        {
            ManifestWriter.WriteManifest(path, new[] { item });
            Assert.Contains("\"акт;1.pdf\"", File.ReadAllLines(path)[1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Item_note_reaches_manifest_column()
    {
        var doc = new DocumentItem { DocId = "D1", Type = "act" };
        doc.Fields["number"] = "1";
        var group = new DocumentGroup { Key = "k" };
        group.Docs.Add(doc);
        var item = new ResultItem
        {
            Group = group,
            FileName = "a.pdf",
            Note = "пропущено пустых страниц: 2",
        };

        var path = TempFile("manifest.csv");
        try
        {
            ManifestWriter.WriteManifest(path, new[] { item });
            Assert.Contains("пропущено пустых страниц: 2", File.ReadAllLines(path)[1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
