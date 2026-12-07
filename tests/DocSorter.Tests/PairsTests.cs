using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// Режим «Пары» не должен склеивать страницы разных PDF. Дефект найден ревью
/// 08.12.2026: при равном времени изменения файлов порядок A1, B1, A2, B2 давал
/// пары из разных файлов.
/// </summary>
public class PairsTests
{
    private static PageRef Page(string source, int index, string text = "лист документа") =>
        new() { SourcePath = source, Index = index, Text = text };

    [Fact]
    public void Pages_from_different_pdfs_are_not_paired()
    {
        var pages = new List<PageRef>
        {
            Page(@"C:\in\a.pdf", 1),
            Page(@"C:\in\b.pdf", 1),
            Page(@"C:\in\a.pdf", 2),
            Page(@"C:\in\b.pdf", 2),
        };

        var pairs = Pipeline.SplitIntoPairs(pages);

        Assert.Equal(2, pairs.Count);
        Assert.All(pairs, pair => Assert.Single(pair.Select(p => p.SourcePath).Distinct()));
        Assert.All(pairs, pair => Assert.Equal(2, pair.Count));
    }

    [Fact]
    public void Two_pages_of_one_pdf_are_one_pair()
    {
        var pages = new List<PageRef> { Page(@"C:\in\a.pdf", 1), Page(@"C:\in\a.pdf", 2) };

        var pairs = Pipeline.SplitIntoPairs(pages);

        Assert.Single(pairs);
        Assert.Equal(2, pairs[0].Count);
    }

    [Fact]
    public void Marker_starts_a_new_pair()
    {
        // Маркер на второй странице: без маркера нарезка по две дала бы [1,2],[3],
        // с маркером — [1],[2,3]. Так тест различает ветки, а не совпадает случайно.
        var pages = new List<PageRef>
        {
            Page(@"C:\in\a.pdf", 1, "лист документа"),
            Page(@"C:\in\a.pdf", 2, "ОРИГИНАЛ НАКЛАДНОЙ №2"),
            Page(@"C:\in\a.pdf", 3, "оборот"),
        };

        var pairs = Pipeline.SplitIntoPairs(pages);

        Assert.Equal(2, pairs.Count);
        Assert.Single(pairs[0]);
        Assert.Equal(2, pairs[1].Count);
    }
}
