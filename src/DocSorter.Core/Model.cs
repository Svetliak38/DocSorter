namespace DocSorter.Core;

/// <summary>Распознанное слово с координатами в пикселях сохранённого изображения.</summary>
public sealed class OcrWord
{
    public required string Text { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
}

/// <summary>Страница исходного PDF.</summary>
public sealed class PageRef
{
    public required string SourcePath { get; init; }
    public int Index { get; init; }              // с 1
    public string ImagePath { get; set; } = "";  // отрендеренный JPEG для выходного PDF
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string Text { get; set; } = "";
    public int Angle { get; set; }
    public string Type { get; set; } = "unknown";
    public double Confidence { get; set; }
    public bool HasStamp { get; set; }

    /// <summary>Слова OCR с координатами — из них строится невидимый текстовый слой.</summary>
    public List<OcrWord> Words { get; } = new();

    /// <summary>Текст взят из слоя PDF, а не распознан: такую страницу можно копировать, а не рендерить.</summary>
    public bool HasTextLayer { get; set; }

    /// <summary>КТК, восстановленный повторным OCR; отдельно от текста страницы.</summary>
    public string ContainerOverride { get; set; } = "";

    public IReadOnlyList<string> ContainerCropCandidates { get; set; } = [];

    public bool IsBlank => Text.Trim().Length < 20;
}

/// <summary>Документ: одна или несколько страниц одного бланка.</summary>
public sealed class DocumentItem
{
    public List<PageRef> Pages { get; } = new();
    public string Type { get; set; } = "unknown";
    public Dictionary<string, string> Fields { get; } = new();
    public List<string> Issues { get; } = new();
    public string? DuplicateOf { get; set; }
    public string DocId { get; set; } = "";

    public string Text => string.Join("\n", Pages.Select(p => p.Text));

    public string Field(string name) => Fields.TryGetValue(name, out var value) ? value : "";

    public bool NeedsReview => Issues.Count > 0 || Type is "unknown" or "";
}

/// <summary>Комплект: акт + счёт-фактура одного заказчика.</summary>
public sealed class DocumentGroup
{
    public required string Key { get; init; }
    public List<DocumentItem> Docs { get; } = new();

    /// <summary>Почему комплект нельзя собрать автоматически (несколько кандидатов).</summary>
    public string? Ambiguous { get; set; }
}

public enum ItemStatus
{
    Ok,
    Review,
    Incomplete,
    Duplicate,
    Error,
}

/// <summary>Один выходной файл и его судьба.</summary>
public sealed class ResultItem
{
    public required DocumentGroup Group { get; init; }
    public string FileName { get; set; } = "";
    public ItemStatus Status { get; set; } = ItemStatus.Ok;
    public string Note { get; set; } = "";
    public string? OutputPath { get; set; }

    public IEnumerable<DocumentItem> Docs => Group.Docs;
}

public sealed class PipelineResult
{
    public List<ResultItem> Items { get; } = new();
    public List<string> Errors { get; } = new();
    public string OutputDir { get; set; } = "";
    public string? RegistryPath { get; set; }
    public string? ManifestPath { get; set; }
    public string? ReviewPath { get; set; }
    public string? ErrorLogPath { get; set; }
    public int FilesTotal { get; set; }
    public int PagesTotal { get; set; }
    public double ElapsedSeconds { get; set; }

    public int Count(ItemStatus status) => Items.Count(i => i.Status == status);
}
