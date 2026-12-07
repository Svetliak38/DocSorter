using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

public class InnTests
{
    [Theory]
    [InlineData("3808049193", true)]
    [InlineData("370254623379", true)]
    [InlineData("370254623378", false)]
    [InlineData("12345", false)]
    [InlineData("", false)]
    public void Validates_checksum(string inn, bool expected)
        => Assert.Equal(expected, InnValidator.IsValid(inn));

    [Fact]
    public void Skips_seller_inn()
    {
        var found = InnValidator.Find("ИНН 3808049193 и ИНН 370254623379", "3808049193");
        Assert.Equal("370254623379", found);
    }
}

public class DateTests
{
    [Theory]
    [InlineData("07.12.2026", "07.12.2026")]
    [InlineData("7 декабря 2026", "07.12.2026")]
    [InlineData("7 декабря 2026 г.", "07.12.2026")]
    public void Normalizes(string raw, string expected)
        => Assert.Equal(expected, Dates.Normalize(raw));

    [Fact]
    public void Finds_date_in_title()
    {
        const string text = "Акт N2 ООГУ-ООО944 от 7 декабря 2026 г.\nоб оказании услуг";
        Assert.Equal("07.12.2026", FieldExtractor.FindDate(text, "act", null));
    }
}

public class NumberTests
{
    private static DocTypeRule ActRule() => new()
    {
        Title = "Акт",
        Number = new List<string>
        {
            @"акт\s*(?:№|N[^\s]{0,2})?\s*[А-ЯЁA-Z]{0,8}[-–—]?\s*([0-9ООЗ](?:[0-9ООЗ\s]{2,11}))",
        },
    };

    [Fact]
    public void Parses_prefixed_number()
    {
        const string text = "Акт N2 ООГУ-ООО944 от 7 декабря 2026 г.\nоб оказании услуг";
        Assert.Equal("000944", FieldExtractor.FindNumber(text, "act", ActRule()));
    }

    [Fact]
    public void Handles_space_inside_number()
    {
        const string text = "Акт N2 ООГУ-ООО9 35 от 7 декабря 2026 г.";
        Assert.Equal("000935", FieldExtractor.FindNumber(text, "act", ActRule()));
    }

    [Fact]
    public void Returns_empty_without_number()
        => Assert.Equal("", FieldExtractor.FindNumber("просто текст", "act", ActRule()));
}

public class NamingTests
{
    [Fact]
    public void Renders_template()
    {
        var values = new Dictionary<string, string>
        {
            ["customer"] = "Иванов Иван Иванович",
            ["number"] = "000123",
            ["date"] = "07.12.2026",
        };
        Assert.Equal("Иванов Иван Иванович — Акт 000123 от 07.12.2026",
            NameBuilder.Render("{customer} — Акт {number} от {date}", values));
    }

    [Fact]
    public void Drops_empty_date()
    {
        var values = new Dictionary<string, string>
        {
            ["customer"] = "Иванов Иван Иванович",
            ["number"] = "000123",
            ["date"] = "",
        };
        Assert.Equal("Иванов Иван Иванович — Акт 000123",
            NameBuilder.Render("{customer} — Акт {number} от {date}", values));
    }

    [Fact]
    public void Sanitizes_invalid_characters()
    {
        var result = NameBuilder.Sanitize("Иванов: \"тест\" / файл");
        Assert.DoesNotContain(":", result);
        Assert.DoesNotContain("\"", result);
        Assert.DoesNotContain("/", result);
    }
}

public class GroupingTests
{
    private static DocumentItem Doc(string type, string inn, string number)
    {
        var document = new DocumentItem { Type = type, DocId = number };
        document.Fields["inn"] = inn;
        document.Fields["number"] = number;
        document.Fields["customer"] = "";
        return document;
    }

    [Fact]
    public void Pairs_act_and_invoice_by_inn()
    {
        var rules = new RulesConfig { Grouping = new GroupingSettings() };
        var groups = GroupBuilder.Build(new List<DocumentItem>
        {
            Doc("act", "370254623379", "1"),
            Doc("invoice", "370254623379", "2"),
        }, rules);

        Assert.Single(groups);
        Assert.Equal(new[] { "act", "invoice" }, groups[0].Docs.Select(d => d.Type));
    }

    [Fact]
    public void Keeps_other_types_separate()
    {
        var rules = new RulesConfig { Grouping = new GroupingSettings() };
        var groups = GroupBuilder.Build(new List<DocumentItem>
        {
            Doc("smgs", "", "111"),
            Doc("smgs", "", "222"),
        }, rules);

        Assert.Equal(2, groups.Count);
    }
}

public class RulesTests
{
    [Fact]
    public void Loads_default_rules_file()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "rules.yaml");
        Assert.True(File.Exists(path), $"нет rules.yaml рядом с тестами: {path}");

        var rules = RulesConfig.Load(path);
        Assert.Contains("act", rules.Types.Keys);
        Assert.Contains("invoice", rules.Types.Keys);
        Assert.Equal("3808049193", rules.SellerInn);
        Assert.True(rules.Types["act"].Detect.Count > 0);
    }
}
