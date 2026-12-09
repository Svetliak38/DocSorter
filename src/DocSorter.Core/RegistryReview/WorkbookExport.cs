using System.IO;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DocSorter.Core.RegistryReview;

internal sealed record CellEdit(string Address, string OldValue, string NewValue, string SourceReference);

internal static class WorkbookExport
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static void Write(string source, string destination, string sheetPart, IReadOnlyList<CellEdit> edits)
    {
        if (edits.Count == 0)
            throw new InvalidDataException("There are no approved changes.");
        if (!sheetPart.StartsWith("xl/worksheets/", StringComparison.Ordinal) ||
            !sheetPart.EndsWith(".xml", StringComparison.Ordinal) ||
            sheetPart["xl/worksheets/".Length..].Contains('/'))
            throw new InvalidDataException("The selected worksheet part is invalid.");

        var target = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(target)!;
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException("The destination already exists. Select a new file name.");

        var temporary = Path.Combine(directory, $".registry-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var original = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var staging = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                original.CopyTo(staging);

            UpdateWorksheet(temporary, sheetPart, edits);
            File.Move(temporary, target, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void UpdateWorksheet(string path, string sheetPart, IReadOnlyList<CellEdit> edits)
    {
        using var workbook = ZipFile.Open(path, ZipArchiveMode.Update);
        if (workbook.Entries.Any(entry => entry.FullName.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Signed workbooks cannot be modified.");
        var entry = workbook.Entries.Where(item => item.FullName == sheetPart).Take(2).ToArray();
        if (entry.Length != 1)
            throw new InvalidDataException("The worksheet part is missing or ambiguous.");

        var worksheet = Load(entry[0]);
        var root = worksheet.Root;
        var data = root?.Element(Main + "sheetData");
        if (root?.Name != Main + "worksheet" || data is null)
            throw new InvalidDataException("The selected part is not a supported worksheet.");
        if (root.Element(Main + "sheetProtection") is not null)
            throw new InvalidDataException("The selected worksheet is protected.");

        var protectedRanges = root.Descendants(Main + "mergeCell").Select(GetRange)
            .Concat(data.Descendants(Main + "f")
                .Where(formula => formula.Attribute("ref") is not null)
                .Select(GetRange)).ToArray();
        var rows = data.Elements(Main + "row").Where(row => row.Attribute("r") is not null)
            .ToLookup(row => (uint)row.Attribute("r")!);
        var sharedEntry = workbook.GetEntry("xl/sharedStrings.xml");
        var sharedStrings = sharedEntry is null
            ? []
            : Load(sharedEntry).Root!.Elements(Main + "si").Select(ReadText).ToArray();
        var changed = new HashSet<Position>();

        foreach (var edit in edits)
        {
            var position = ParseAddress(edit.Address);
            if (!changed.Add(position))
                throw new InvalidDataException($"More than one change targets {edit.Address}.");
            if (protectedRanges.Any(range => range.Contains(position)))
                throw new InvalidDataException($"Cell {edit.Address} belongs to a merged or formula range.");
            var matchingRows = rows[(uint)position.Row].Take(2).ToArray();
            if (matchingRows.Length != 1)
                throw new InvalidDataException($"Row {position.Row} is missing or ambiguous.");

            var row = matchingRows[0];
            var cells = row.Elements(Main + "c").Select(cell => (Cell: cell,
                Position: ParseAddress((string?)cell.Attribute("r") ?? ""))).ToArray();
            var matchingCells = cells.Where(item => item.Position == position).Take(2).ToArray();
            if (matchingCells.Length > 1)
                throw new InvalidDataException($"Cell {edit.Address} occurs more than once.");
            var cell = matchingCells.Length == 1 ? matchingCells[0].Cell : null;
            if (cell?.Element(Main + "f") is not null)
                throw new InvalidDataException($"Cell {edit.Address} contains a formula.");
            if (cell?.Attribute("cm") is not null || cell?.Attribute("vm") is not null)
                throw new InvalidDataException($"Cell {edit.Address} has unsupported cell metadata.");
            if (!string.Equals(ReadValue(cell, sharedStrings), edit.OldValue, StringComparison.Ordinal))
                throw new InvalidDataException($"Cell {edit.Address} changed after review.");
            if (edit.NewValue.Length > 32767)
                throw new InvalidDataException($"The value for {edit.Address} exceeds Excel's text limit.");
            XmlConvert.VerifyXmlChars(edit.NewValue);

            if (cell is null)
            {
                cell = new XElement(Main + "c", new XAttribute("r", edit.Address));
                var next = cells.FirstOrDefault(item => item.Position.Column > position.Column).Cell;
                var extensionList = row.Element(Main + "extLst");
                if (next is not null)
                    next.AddBeforeSelf(cell);
                else if (extensionList is not null)
                    extensionList.AddBeforeSelf(cell);
                else
                    row.Add(cell);
                row.Attribute("spans")?.Remove();
            }

            cell.Elements().Where(child => child.Name == Main + "v" || child.Name == Main + "is").Remove();
            cell.SetAttributeValue("t", "inlineStr");
            // Excel interprets literal _xNNNN_ sequences in text as character escapes.
            var value = System.Text.RegularExpressions.Regex.Replace(edit.NewValue, "_(?=x[0-9a-fA-F]{4}_)", "_x005F_");
            cell.AddFirst(new XElement(Main + "is",
                new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value)));
        }

        var dimension = root.Element(Main + "dimension");
        if (dimension?.Attribute("ref") is not null)
        {
            var range = GetRange(dimension);
            if (changed.Any(position => !range.Contains(position)))
            {
                var topLeft = new Position(Math.Min(range.Start.Column, changed.Min(position => position.Column)),
                    Math.Min(range.Start.Row, changed.Min(position => position.Row)));
                var bottomRight = new Position(Math.Max(range.End.Column, changed.Max(position => position.Column)),
                    Math.Max(range.End.Row, changed.Max(position => position.Row)));
                dimension.SetAttributeValue("ref", $"{FormatAddress(topLeft)}:{FormatAddress(bottomRight)}");
            }
        }

        using var output = entry[0].Open();
        output.SetLength(0);
        using var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
            NewLineHandling = NewLineHandling.Entitize,
            OmitXmlDeclaration = worksheet.Declaration is null
        });
        worksheet.Save(writer);
    }

    private static XDocument Load(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static string ReadValue(XElement? cell, string[] sharedStrings)
    {
        if (cell is null)
            return "";
        var value = (string?)cell.Element(Main + "v") ?? "";
        return (string?)cell.Attribute("t") switch
        {
            "inlineStr" => ReadText(cell),
            "s" when int.TryParse(value, out var index) && (uint)index < sharedStrings.Length => sharedStrings[index],
            "s" => throw new InvalidDataException("Invalid shared string index in the target cell."),
            "e" => throw new InvalidDataException("The target cell contains an Excel error."),
            _ => value
        };
    }

    private static string ReadText(XElement item) =>
        string.Concat(item.Descendants(Main + "t").Where(text => !text.Ancestors(Main + "rPh").Any())
            .Select(text => text.Value));

    private static CellRange GetRange(XElement element)
    {
        var parts = ((string?)element.Attribute("ref") ?? "").Split(':');
        if (parts.Length is < 1 or > 2)
            throw new InvalidDataException("Invalid worksheet range.");
        var start = ParseAddress(parts[0]);
        var end = ParseAddress(parts[^1]);
        if (start.Column > end.Column || start.Row > end.Row)
            throw new InvalidDataException("Invalid worksheet range order.");
        return new CellRange(start, end);
    }

    private static Position ParseAddress(string address)
    {
        var start = address.TakeWhile(char.IsAsciiLetterUpper).Count();
        if (start is < 1 or > 3 || start == address.Length || address[start] == '0' ||
            !int.TryParse(address.AsSpan(start), NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            || row is < 1 or > 1048576)
            throw new InvalidDataException($"Invalid cell address: {address}");
        var column = 0;
        foreach (var letter in address.AsSpan(0, start))
            column = column * 26 + letter - 'A' + 1;
        if (column > 16384)
            throw new InvalidDataException($"Invalid cell address: {address}");
        return new Position(column, row);
    }

    private static string FormatAddress(Position position)
    {
        var letters = "";
        for (var column = position.Column; column > 0; column = (column - 1) / 26)
            letters = (char)('A' + (column - 1) % 26) + letters;
        return letters + position.Row.ToString(CultureInfo.InvariantCulture);
    }

    private readonly record struct Position(int Column, int Row);
    private readonly record struct CellRange(Position Start, Position End)
    {
        public bool Contains(Position position) => position.Column >= Start.Column && position.Column <= End.Column &&
            position.Row >= Start.Row && position.Row <= End.Row;
    }
}
