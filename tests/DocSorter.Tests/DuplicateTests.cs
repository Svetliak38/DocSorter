using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// Дубли не должны склеивать разные документы. Дефект найден ревью 08.12.2026
/// (Logic.cs: номер без даты или без заказчика давал ложный дубль).
/// </summary>
public class DuplicateTests
{
    private static DocumentItem Doc(string id, string number, string customer, string date = "07.12.2026")
    {
        var doc = new DocumentItem { DocId = id, Type = "act" };
        doc.Fields["number"] = number;
        doc.Fields["customer"] = customer;
        doc.Fields["date"] = date;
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
    public void Same_number_and_customer_without_date_is_not_duplicate()
    {
        var first = Doc("D1", "123", "ООО Альфа", "");
        var second = Doc("D2", "123", "ООО Альфа", "");

        DuplicateDetector.Mark(new List<DocumentItem> { first, second });

        Assert.Null(second.DuplicateOf);
    }

    [Fact]
    public void Same_number_date_and_customer_is_duplicate()
    {
        var first = Doc("D1", "123", "ООО Альфа");
        var second = Doc("D2", "123", "ООО Альфа");

        DuplicateDetector.Mark(new List<DocumentItem> { first, second });

        Assert.Equal("D1", second.DuplicateOf);
    }

    [Fact]
    public void Number_without_any_other_field_is_not_duplicate()
    {
        var first = Doc("D1", "123", "", "");
        var second = Doc("D2", "123", "", "");

        DuplicateDetector.Mark(new List<DocumentItem> { first, second });

        Assert.Null(second.DuplicateOf);
    }

    [Fact]
    public void Same_fields_with_different_page_counts_goes_to_review()
    {
        var first = Doc("D1", "123", "ООО Альфа");
        first.Pages.Add(new PageRef { SourcePath = @"C:\in\a.pdf", Index = 1, Text = "титул" });

        var second = Doc("D2", "123", "ООО Альфа");
        second.Pages.Add(new PageRef { SourcePath = @"C:\in\b.pdf", Index = 1, Text = "титул" });
        second.Pages.Add(new PageRef { SourcePath = @"C:\in\b.pdf", Index = 2, Text = "приложение" });

        DuplicateDetector.Mark(new List<DocumentItem> { first, second });

        Assert.Null(second.DuplicateOf);
        Assert.Contains(second.Issues, issue => issue.Contains("возможный дубль"));
    }
}
