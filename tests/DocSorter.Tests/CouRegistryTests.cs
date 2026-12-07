using ClosedXML.Excel;
using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// Реестр контейнеров: шапка не в первой строке, спорные и пустые собственники.
/// Дефекты найдены ревью и прогоном 08.12.2026.
/// </summary>
public class CouRegistryTests
{
    private static string MakeRegistry(params string[][] rows)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cou-{Guid.NewGuid():N}.xlsx");
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Контейнеры");
        for (var i = 0; i < rows.Length; i++)
            for (var j = 0; j < rows[i].Length; j++)
                sheet.Cell(i + 1, j + 1).Value = rows[i][j];
        workbook.SaveAs(path);
        return path;
    }

    private static void Cleanup(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    [Fact]
    public void Header_below_report_title_is_found()
    {
        var path = MakeRegistry(
            new[] { "Реестр контейнеров на 08.12.2026" },
            new[] { "№", "Номер контейнера", "Собственник" },
            new[] { "1", "PFTU4406928", "ООО Альфа" });
        try
        {
            var data = CouRegistry.Load(path);
            Assert.Equal(1, data.Count);
            Assert.True(data.TryGetValue("PFTU4406928", out var owner));
            Assert.Equal("ООО Альфа", owner);
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void Two_owners_for_one_container_are_ambiguous()
    {
        var path = MakeRegistry(
            new[] { "Номер контейнера", "Собственник" },
            new[] { "CICU2492884", "ООО Альфа" },
            new[] { "CICU2492884", "ООО Бета" });
        try
        {
            var data = CouRegistry.Load(path);
            Assert.Contains("CICU2492884", data.Ambiguous);
            Assert.False(data.TryGetValue("CICU2492884", out _));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void Container_without_owner_is_marked()
    {
        var path = MakeRegistry(
            new[] { "Номер контейнера", "Собственник" },
            new[] { "CAXU9829779", "" },
            new[] { "PFTU4402603", "Реф партнер" });
        try
        {
            var data = CouRegistry.Load(path);
            Assert.Contains("CAXU9829779", data.NoOwner);
            Assert.Equal(1, data.Count);
        }
        finally
        {
            Cleanup(path);
        }
    }
}
