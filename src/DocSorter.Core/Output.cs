using System.Text;
using ClosedXML.Excel;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace DocSorter.Core;

/// <summary>Сборка выходного PDF: страницы с текстовым слоем импортируются как есть,
/// сканы — изображение A4 с невидимым слоем распознанных слов.</summary>
public static class PdfMerger
{
    private const double A4Width = 595.28;
    private const double A4Height = 841.89;

    public static List<PageRef> Merge(IEnumerable<DocumentItem> documents, string targetPath)
    {
        var lostText = new List<PageRef>();
        using var pdf = new PdfDocument();
        pdf.Info.Title = Path.GetFileNameWithoutExtension(targetPath);
        pdf.Info.Creator = "DocSorter";

        foreach (var document in documents)
        {
            foreach (var page in document.Pages)
            {
                // Страница с текстовым слоем копируется как есть: текст остаётся
                // выделяемым и извлекаемым, поворот и размеры исходника сохраняются.
                if (page.HasTextLayer && TryAppendOriginalPage(pdf, page)) continue;
                if (page.HasTextLayer) lostText.Add(page);

                using var image = XImage.FromFile(page.ImagePath);
                var landscape = image.PixelWidth > image.PixelHeight;
                var boxWidth = landscape ? A4Height : A4Width;
                var boxHeight = landscape ? A4Width : A4Height;

                var scale = Math.Min(boxWidth / image.PixelWidth, boxHeight / image.PixelHeight);
                var drawWidth = image.PixelWidth * scale;
                var drawHeight = image.PixelHeight * scale;
                var offsetX = (boxWidth - drawWidth) / 2;
                var offsetY = (boxHeight - drawHeight) / 2;

                var pdfPage = pdf.AddPage();
                pdfPage.Width = XUnit.FromPoint(boxWidth);
                pdfPage.Height = XUnit.FromPoint(boxHeight);

                using var gfx = XGraphics.FromPdfPage(pdfPage);
                gfx.DrawImage(image, offsetX, offsetY, drawWidth, drawHeight);

                // Невидимый слой для поиска: слова OCR поверх того же изображения,
                // координаты пересчитаны в точки страницы тем же масштабом.
                if (page.Words.Count > 0 && !TryDrawInvisibleWords(gfx, page, offsetX, offsetY,
                        drawWidth / Math.Max(1, page.ImageWidth),
                        drawHeight / Math.Max(1, page.ImageHeight)))
                {
                    lostText.Add(page);
                }
            }
        }

        pdf.Save(targetPath);
        return lostText;
    }

    /// <summary>
    /// Невидимые слова поверх изображения: текст прозрачный, но остаётся в файле,
    /// поэтому поиск и выделение работают.
    /// </summary>
    private static bool TryDrawInvisibleWords(
        XGraphics gfx, PageRef page, double offsetX, double offsetY, double scaleX, double scaleY)
    {
        try
        {
            var brush = new XSolidBrush(XColor.FromArgb(0, 0, 0, 0));
            foreach (var word in page.Words)
            {
                if (string.IsNullOrWhiteSpace(word.Text)) continue;

                var height = Math.Max(4.0, word.Height * scaleY);
                var size = Math.Round(height * 0.85, 1);
                if (!WordFonts.TryGetValue(size, out var font))
                {
                    font = new XFont("Arial", size, XFontStyleEx.Regular);
                    WordFonts[size] = font;
                }

                var x = offsetX + word.X * scaleX;
                var y = offsetY + word.Y * scaleY;
                gfx.DrawString(word.Text, font, brush,
                    new XRect(x, y, Math.Max(1, word.Width * scaleX), height),
                    XStringFormats.TopLeft);
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static readonly Dictionary<double, XFont> WordFonts = new();

    /// <summary>
    /// Импорт исходной страницы: текст сохраняется, а не превращается в картинку.
    /// Не получилось (битый файл, чужой формат) — false, тогда страница рисуется как JPEG.
    /// </summary>
    private static bool TryAppendOriginalPage(PdfDocument target, PageRef page)
    {
        try
        {
            using var source = PdfReader.Open(page.SourcePath, PdfDocumentOpenMode.Import);
            if (page.Index < 1 || page.Index > source.PageCount) return false;
            target.AddPage(source.Pages[page.Index - 1]);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>Реестр Excel: документы, проверка, итоги.</summary>
public static class ExcelRegistry
{
    private static readonly string[] Columns =
    {
        "№", "Файл", "Тип", "Заказчик", "ИНН", "Номер", "Контейнер", "Собственник", "Дата",
        "Сумма", "Стр.", "Статус", "Исходные файлы", "Комментарий", "Вагон",
    };

    private static readonly double[] Widths = { 6, 46, 20, 32, 15, 14, 16, 24, 11, 12, 6, 13, 46, 40, 12 };

    public static void Write(string path, IReadOnlyList<ResultItem> items, IReadOnlyDictionary<string, string> meta)
    {
        using var workbook = new XLWorkbook();

        var sheet = workbook.Worksheets.Add("Документы");
        WriteHeader(sheet, Columns, Widths);

        var row = 2;
        var number = 1;
        foreach (var item in items)
        {
            var document = item.Docs.FirstOrDefault();
            if (document == null)
            {
                // Файл без документа (битый, зашифрован, все страницы пустые) — строка остаётся,
                // иначе файл теряется из реестра при живом манифесте.
                var lost = new object?[]
                {
                    number++, item.FileName, "", "", "", "", "", "", "", "", 0,
                    StatusText(item.Status), item.FileName, item.Note, "",
                };
                for (var column = 1; column <= lost.Length; column++)
                    sheet.Cell(row, column).Value = lost[column - 1]?.ToString() ?? "";
                sheet.Cell(row, 12).Style.Fill.BackgroundColor = StatusColor(item.Status);
                row++;
                continue;
            }

            var types = string.Join(" + ", item.Docs
                .Select(d => d.Field("title").Length > 0 ? d.Field("title") : d.Type)
                .Distinct().OrderBy(t => t));
            var values = new object?[]
            {
                number++, item.FileName, types, document.Field("customer"), document.Field("inn"),
                document.Field("number"), document.Field("container"), document.Field("owner"),
                document.Field("date"),
                document.Field("amount"),
                item.Docs.Sum(d => d.Pages.Count), StatusText(item.Status),
                string.Join("; ", item.Docs.SelectMany(d => d.Pages.Select(p => p.SourcePath))
                    .Distinct().Select(Path.GetFileName)),
                item.Note,
                document.Field("wagon"),
            };

            for (var column = 1; column <= values.Length; column++)
                sheet.Cell(row, column).Value = values[column - 1]?.ToString() ?? "";

            sheet.Cell(row, 12).Style.Fill.BackgroundColor = StatusColor(item.Status);
            row++;
        }

        if (items.Count > 0)
        {
            sheet.Range(1, 1, row - 1, Columns.Length).SetAutoFilter();
            sheet.Columns().AdjustToContents();
            for (var i = 0; i < Widths.Length; i++)
                sheet.Column(i + 1).Width = Math.Min(sheet.Column(i + 1).Width, Widths[i]);
        }

        var review = workbook.Worksheets.Add("Проверка");
        WriteHeader(review, new[] { "Файл", "Тип", "Причина", "Источник" }, new double[] { 46, 18, 52, 40 });
        row = 2;
        foreach (var item in items.Where(i => i.Status is ItemStatus.Review or ItemStatus.Incomplete or ItemStatus.Error))
        {
            var document = item.Docs.FirstOrDefault();
            review.Cell(row, 1).Value = item.FileName;
            if (document == null)
            {
                review.Cell(row, 2).Value = "";
                review.Cell(row, 3).Value = item.Note;
                review.Cell(row, 4).Value = item.FileName;
                row++;
                continue;
            }
            review.Cell(row, 2).Value = document.Field("title").Length > 0 ? document.Field("title") : document.Type;
            review.Cell(row, 3).Value = item.Note.Length > 0 ? item.Note : StatusText(item.Status);
            review.Cell(row, 4).Value = string.Join("; ", document.Pages.Select(p => Path.GetFileName(p.SourcePath))
                .Distinct());
            row++;
        }

        review.Columns().AdjustToContents();

        var summary = workbook.Worksheets.Add("Итоги");
        WriteHeader(summary, new[] { "Показатель", "Значение" }, new double[] { 42, 24 });
        var lines = new (string Label, string Value)[]
        {
            ("Обработано файлов", meta.GetValueOrDefault("files", "0")),
            ("Страниц", meta.GetValueOrDefault("pages", "0")),
            ("Выходных документов", items.Count.ToString()),
            ("Полных", items.Count(i => i.Status == ItemStatus.Ok).ToString()),
            ("Требуют проверки", items.Count(i => i.Status == ItemStatus.Review).ToString()),
            ("Неполные комплекты", items.Count(i => i.Status == ItemStatus.Incomplete).ToString()),
            ("Дубли", items.Count(i => i.Status == ItemStatus.Duplicate).ToString()),
            ("Ошибки", items.Count(i => i.Status == ItemStatus.Error).ToString()),
            ("Время, с", meta.GetValueOrDefault("elapsed", "")),
            ("Дата", meta.GetValueOrDefault("finished", "")),
            ("Правила", meta.GetValueOrDefault("rules", "")),
        };

        row = 2;
        foreach (var (label, value) in lines)
        {
            summary.Cell(row, 1).Value = label;
            summary.Cell(row, 2).Value = value;
            row++;
        }

        workbook.SaveAs(path);
    }

    private static void WriteHeader(IXLWorksheet sheet, string[] columns, double[] widths)
    {
        for (var i = 0; i < columns.Length; i++)
        {
            var cell = sheet.Cell(1, i + 1);
            cell.Value = columns[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.WrapText = true;
            sheet.Column(i + 1).Width = widths[i];
        }

        sheet.Row(1).Height = 28;
        sheet.SheetView.FreezeRows(1);
    }

    private static string StatusText(ItemStatus status) => status switch
    {
        ItemStatus.Ok => "готово",
        ItemStatus.Review => "проверить",
        ItemStatus.Incomplete => "неполный",
        ItemStatus.Duplicate => "дубль",
        _ => "ошибка",
    };

    private static XLColor StatusColor(ItemStatus status) => status switch
    {
        ItemStatus.Ok => XLColor.FromHtml("#E2EFDA"),
        ItemStatus.Review => XLColor.FromHtml("#FFF2CC"),
        ItemStatus.Incomplete => XLColor.FromHtml("#FCE4D6"),
        ItemStatus.Duplicate => XLColor.FromHtml("#EDEDED"),
        _ => XLColor.FromHtml("#F8CBAD"),
    };
}

/// <summary>Манифест и очередь проверки (CSV с разделителем «;»).</summary>
public static class ManifestWriter
{
    public static void WriteManifest(string path, IReadOnlyList<ResultItem> items)
    {
        var builder = new StringBuilder();
        builder.AppendLine("doc_id;type;filename;status;pages;sources;note");
        foreach (var item in items)
        {
            // Файл, из которого не собрался документ (битый, зашифрован, все страницы пустые),
            // всё равно остаётся в манифесте: «не потерять ни одного файла» (ТЗ, KPI).
            if (!item.Docs.Any())
            {
                builder.AppendLine(JoinCsv(
                    "", "", item.FileName, item.Status.ToString(), "0", item.FileName, item.Note));
                continue;
            }

            foreach (var document in item.Docs)
            {
                // В note идут и замечания документа, и общий комментарий строки.
                // Сравниваем целые причины, а не подстроки: короткая причина
                // не должна исчезнуть внутри длинной.
                var parts = new List<string>();
                void AddPart(string value)
                {
                    foreach (var piece in value.Split("; ", StringSplitOptions.RemoveEmptyEntries))
                    {
                        var trimmed = piece.Trim();
                        if (trimmed.Length > 0 && !parts.Contains(trimmed, StringComparer.Ordinal))
                            parts.Add(trimmed);
                    }
                }

                if (item.Note.Length > 0) AddPart(item.Note);
                foreach (var issue in document.Issues) AddPart(issue);

                var note = string.Join("; ", parts);

                builder.AppendLine(JoinCsv(
                    document.DocId, document.Type, item.FileName, item.Status.ToString(),
                    document.Pages.Count.ToString(),
                    string.Join("; ", document.Pages.Select(p => Path.GetFileName(p.SourcePath)).Distinct()),
                    note));
            }
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
    }

    public static void WriteReview(string path, IReadOnlyList<ResultItem> items)
    {
        var builder = new StringBuilder();
        builder.AppendLine("doc_id;type;reason;source;fragment");
        foreach (var item in items.Where(i => i.Status is ItemStatus.Review or ItemStatus.Incomplete or ItemStatus.Error))
        {
            if (!item.Docs.Any())
            {
                builder.AppendLine(JoinCsv("", "", item.Note, item.FileName, ""));
                continue;
            }

            foreach (var document in item.Docs)
            {
                var reasons = document.Issues.Count > 0 ? string.Join("; ", document.Issues) : item.Note;
                var fragment = string.Join(" ", document.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (fragment.Length > 300) fragment = fragment[..300];
                builder.AppendLine(JoinCsv(
                    document.DocId, document.Type, reasons,
                    string.Join("; ", document.Pages.Select(p => Path.GetFileName(p.SourcePath)).Distinct()),
                    fragment));
            }
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
    }

    /// <summary>Поле CSV: кавычки, если внутри «;», кавычка или перевод строки (RFC 4180).</summary>
    private static string Csv(string value)
    {
        if (value.IndexOfAny(new[] { ';', '"', '\r', '\n' }) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string JoinCsv(params string[] fields) =>
        string.Join(';', fields.Select(Csv));

    /// <summary>errors.log — отчёт об ошибках обработки (FR-9.6 ТЗ).</summary>
    public static void WriteErrors(string path, IReadOnlyList<string> errors)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"# {DateTime.Now:dd.MM.yyyy HH:mm} — ошибок: {errors.Count}");
        foreach (var error in errors)
            builder.AppendLine(error);
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
    }
}
