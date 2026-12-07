using DocSorter.Core;
using Xunit;

namespace DocSorter.Tests;

/// <summary>
/// Номер документа из чистого текста. Дефект найден на прогоне 08.12.2026:
/// шаблон захватывал «о» из «от», и номер 123 превращался в 1230.
/// </summary>
public class NumberExtractionTests
{
    private static readonly DocTypeRule ActRule = new()
    {
        Title = "Акт",
        Number = new List<string>
        {
            @"акт\s*(?:№|N[^\s]{0,2})?\s*[А-ЯЁA-Z]{0,8}[-–—]?\s*([0-9ООЗ](?:[0-9ООЗ\s]{2,11}))",
        },
    };

    [Fact]
    public void Act_number_is_not_merged_with_ot()
    {
        Assert.Equal("123", FieldExtractor.FindNumber("Акт № 123 от 07.12.2026", "act", ActRule));
    }

    [Fact]
    public void Leading_zeros_are_preserved()
    {
        Assert.Equal("00000365",
            FieldExtractor.FindNumber("Счёт-фактура № 00000365 от 26.12.2011", "invoice", null));
    }

    [Fact]
    public void Ocr_zero_letters_inside_number_are_digits()
    {
        Assert.Equal("000944",
            FieldExtractor.FindNumber("Акт N2 ООГУ-ООО944 от 7 декабря 2026 г.", "act", ActRule));
    }

    [Fact]
    public void Lone_ocr_three_before_ot_is_kept()
    {
        // «12 З от» — одиночная «З» это 3, а не обрывок слова: номер 123.
        Assert.Equal("123", FieldExtractor.FindNumber("Акт № 12 З от 07.12.2026", "act", ActRule));
    }
}
