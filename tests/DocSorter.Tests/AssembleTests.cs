using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// Сборка документов: страницы разных PDF не должны попадать в один документ.
/// Дефект найден ревью 08.12.2026 (Pipeline.cs:110-135 → Logic.cs:85-124).
/// </summary>
public class AssembleTests
{
    private static PageRef Page(string source, int index, string text = "текст страницы", string type = "act") =>
        new() { SourcePath = source, Index = index, Text = text, Type = type };

    [Fact]
    public void Different_pdfs_are_never_glued_even_without_numbers()
    {
        var pages = new List<PageRef>
        {
            Page(@"C:\in\a.pdf", 1, "Акт об оказании услуг"),
            Page(@"C:\in\b.pdf", 1, "Акт об оказании услуг"),
        };

        var docs = DocumentAssembler.Assemble(pages, split: true, new RulesConfig());

        Assert.Equal(2, docs.Count);
        Assert.Equal(@"C:\in\a.pdf", docs[0].Pages[0].SourcePath);
        Assert.Equal(1, docs[0].Pages[0].Index);
        Assert.Equal(@"C:\in\b.pdf", docs[1].Pages[0].SourcePath);
        Assert.Equal(1, docs[1].Pages[0].Index);
    }

    [Fact]
    public void Pages_of_one_pdf_stay_together()
    {
        var pages = new List<PageRef>
        {
            Page(@"C:\in\a.pdf", 1),
            Page(@"C:\in\a.pdf", 2),
            Page(@"C:\in\a.pdf", 3),
        };

        var docs = DocumentAssembler.Assemble(pages, split: true, new RulesConfig());

        Assert.Single(docs);
        Assert.Equal(3, docs[0].Pages.Count);
    }

    [Fact]
    public void Blank_page_splits_the_block()
    {
        var pages = new List<PageRef>
        {
            Page(@"C:\in\a.pdf", 1),
            Page(@"C:\in\a.pdf", 2, "", "blank"),
            Page(@"C:\in\a.pdf", 3),
        };

        var docs = DocumentAssembler.Assemble(pages, split: true, new RulesConfig());

        Assert.Equal(2, docs.Count);
        Assert.Equal(1, docs[0].Pages.Count);
        Assert.Equal(1, docs[1].Pages.Count);
    }
}
