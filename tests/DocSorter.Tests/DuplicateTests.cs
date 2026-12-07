using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// Дубли не должны склеивать разные документы. Дефект найден ревью 08.12.2026
/// (Logic.cs: одинаковый номер + пустые ИНН/дата давали ложный дубль).
/// </summary>
public class DuplicateTests
{
    private static DocumentItem Doc(string id, string number, string customer)
    {
        var doc = new DocumentItem { DocId = id, Type = "act" };
        doc.Fields["number"] = number;
        doc.Fields["customer"] = customer;
        return doc;
    }

    [Fact]
    public void Same_number_different_customers_is_not_duplicate()
    {
        var first = Doc("D1", "123", "ООО Альфа");
        var second = Doc("D2", "123", "ООО Бета");

        DuplicateDetector.Mark(new List<DocumentItem> { first, second });

        Assert.Null(second.DuplicateOf);
    }

    [Fact]
    public void Same_fields_is_duplicate()
    {
        var first = Doc("D1", "123", "ООО Альфа");
        var second = Doc("D2", "123", "ООО Альфа");

        DuplicateDetector.Mark(new List<DocumentItem> { first, second });

        Assert.Equal("D1", second.DuplicateOf);
    }

    [Fact]
    public void Number_without_any_other_field_is_not_duplicate()
    {
        var first = Doc("D1", "123", "");
        var second = Doc("D2", "123", "");

        DuplicateDetector.Mark(new List<DocumentItem> { first, second });

        Assert.Null(second.DuplicateOf);
    }
}
