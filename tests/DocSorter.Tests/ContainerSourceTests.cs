using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// Контейнер документа берётся из текста, а не из имени файла: иначе имя подменяет
/// настоящий контейнер и уводит файл чужому собственнику (ревью 08.12.2026).
/// </summary>
public class ContainerSourceTests
{
    [Fact]
    public void Text_container_wins_over_file_name()
    {
        var found = ContainerValidator.Find(
            "Сведения о контейнере: CICU2492884, 45G1",
            @"C:\in\PFTU4406928.pdf");

        Assert.Equal("CICU2492884", found);
    }

    [Fact]
    public void File_name_is_used_when_text_has_no_container()
    {
        var found = ContainerValidator.Find(
            "просто текст без номера",
            @"C:\in\PFTU4406928.pdf");

        Assert.Equal("PFTU4406928", found);
    }
}
