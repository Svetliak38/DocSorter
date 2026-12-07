using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DocSorter.Core;

/// <summary>Определение типа страницы по весам правил.</summary>
public static class PageClassifier
{
    /// <summary>Определение типа по тексту (без PageRef) — для тестов.</summary>
    public static string ClassifyText(string text, IReadOnlyDictionary<string, DocTypeRule> types)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 20) return "blank";

        var bestType = "unknown";
        var bestScore = 0.0;

        foreach (var (name, rule) in types)
        {
            var score = rule.Detect.Where(d => d.Matches(text)).Sum(d => d.Weight);
            if (score >= rule.MinScore && score > bestScore)
            {
                bestScore = score;
                bestType = name;
            }
        }

        return bestType;
    }

    public static void Classify(PageRef page, RulesConfig rules)
    {
        if (page.IsBlank)
        {
            page.Type = "blank";
            page.Confidence = 1;
            return;
        }

        var bestType = "unknown";
        var bestScore = 0.0;

        foreach (var (name, rule) in rules.Types)
        {
            var score = rule.Detect.Where(d => d.Matches(page.Text)).Sum(d => d.Weight);
            if (score >= rule.MinScore && score > bestScore)
            {
                bestScore = score;
                bestType = name;
            }
        }

        page.Type = bestType;
        page.Confidence = Math.Min(1.0, bestScore / 6.0);
    }
}

/// <summary>Сборка страниц в документы и деление блоков.</summary>
public static class DocumentAssembler
{
    public static List<DocumentItem> Assemble(
        IReadOnlyList<PageRef> pages, bool split, RulesConfig rules)
    {
        var documents = new List<DocumentItem>();

        if (!split)
        {
            foreach (var page in pages.Where(p => p.Type != "blank"))
                documents.Add(new DocumentItem { Type = page.Type }.WithPage(page));
            return documents;
        }

        var current = new List<PageRef>();
        var currentSignature = Array.Empty<string>();

        void Flush()
        {
            if (current.Count == 0) return;
            var document = new DocumentItem { Type = current[0].Type };
            document.Pages.AddRange(current);
            documents.Add(document);
            current = new List<PageRef>();
        }

        foreach (var page in pages)
        {
            if (page.Type == "blank")
            {
                Flush();
                continue;
            }

            var signature = Signature(page, rules);
            // Граница исходного PDF: страницы разных файлов никогда не склеиваются,
            // даже если тип и поля совпали (два акта без номера — разные документы).
            if (current.Count > 0 &&
                (current[0].SourcePath != page.SourcePath || IsNewDocument(currentSignature, signature)))
                Flush();

            current.Add(page);
            currentSignature = signature;
        }

        Flush();
        return documents;
    }

    private static string[] Signature(PageRef page, RulesConfig rules)
    {
        var probe = new DocumentItem { Type = page.Type }.WithPage(page);
        FieldExtractor.Extract(probe, rules);
        return new[]
        {
            page.Type,
            probe.Field("number"),
            probe.Field("customer").ToLowerInvariant(),
            probe.Field("date"),
        };
    }

    private static bool IsNewDocument(string[] current, string[] next)
    {
        if (current[0] != next[0]) return true;
        for (var i = 1; i < current.Length; i++)
            if (current[i].Length > 0 && next[i].Length > 0 && current[i] != next[i])
                return true;
        return false;
    }

    private static DocumentItem WithPage(this DocumentItem document, PageRef page)
    {
        document.Pages.Add(page);
        return document;
    }
}

/// <summary>Группировка документов в комплекты.</summary>
public static class GroupBuilder
{
    public static List<DocumentGroup> Build(List<DocumentItem> documents, RulesConfig rules)
    {
        var pairs = rules.Grouping.Pairs.ToHashSet();
        var groups = new List<DocumentGroup>();

        var paired = documents.Where(d => pairs.Contains(d.Type)).ToList();
        var others = documents.Where(d => !pairs.Contains(d.Type)).ToList();

        foreach (var innGroup in paired
                     .Where(d => d.Field("inn").Length > 0)
                     .GroupBy(d => d.Field("inn")))
        {
            var docs = innGroup.ToList();
            var remaining = new List<DocumentItem>(docs);

            // 1) Номер реализации — подтверждение связи акта и счёта-фактуры.
            foreach (var bucket in docs
                         .Where(d => d.Field("realization").Length > 0)
                         .GroupBy(d => d.Field("realization")))
            {
                var items = bucket.ToList();
                if (items.Count(d => d.Type == "act") != 1) continue;
                if (items.Count(d => d.Type == "invoice") != 1) continue;
                if (HasContractConflict(items)) continue;

                var deal = new DocumentGroup { Key = $"inn:{innGroup.Key}:real:{bucket.Key}" };
                deal.Docs.AddRange(items);
                groups.Add(deal);
                foreach (var document in items) remaining.Remove(document);
            }

            // 2) Прямая ссылка счёта на номер акта: «к акту № ...».
            // Уникальность проверяем с обеих сторон: один счёт — один акт, и на акт
            // не должно ссылаться несколько счетов. Конфликт номеров реализации
            // ссылку не отменяет: это не подтверждение связи, а повод для проверки.
            var candidates = new List<(DocumentItem Act, DocumentItem Invoice)>();
            foreach (var invoice in remaining.Where(d => d.Type == "invoice"))
            {
                var act = FindReferencedAct(invoice, remaining);
                if (act != null) candidates.Add((act, invoice));
            }

            var sharedActs = candidates
                .GroupBy(c => c.Act.DocId)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToHashSet();
            var sharedInvoices = candidates
                .Where(c => sharedActs.Contains(c.Act.DocId))
                .Select(c => c.Invoice)
                .ToHashSet();

            foreach (var candidate in candidates)
            {
                if (sharedActs.Contains(candidate.Act.DocId)) continue;
                if (HasContractConflict(new[] { candidate.Act, candidate.Invoice })) continue;
                if (HasRealizationConflict(candidate.Act, candidate.Invoice)) continue;

                var deal = new DocumentGroup { Key = $"inn:{innGroup.Key}:ref:{candidate.Act.DocId}" };
                deal.Docs.Add(candidate.Act);
                deal.Docs.Add(candidate.Invoice);
                groups.Add(deal);
                remaining.Remove(candidate.Act);
                remaining.Remove(candidate.Invoice);
            }

            // 3) Связь не подтверждена — не склеиваем и объясняем причину.
            var realizations = docs.Select(d => d.Field("realization"))
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var document in remaining)
            {
                var single = new DocumentGroup { Key = $"{document.Type}:{document.DocId}" };
                single.Docs.Add(document);
                single.Ambiguous = sharedActs.Contains(document.DocId) || sharedInvoices.Contains(document)
                    ? "на акт ссылаются несколько счетов — связь не подтверждена"
                    : ConflictReason(document, realizations, docs.Count);
                groups.Add(single);
            }
        }
        // Без ИНН связь не доказана: совпадения фамилии недостаточно, чтобы
        // вложить счёт в уже собранный комплект. Каждый документ — отдельно.
        foreach (var document in paired.Where(d => d.Field("inn").Length == 0))
        {
            var single = new DocumentGroup { Key = $"noinn:{document.Type}:{document.DocId}" };
            single.Docs.Add(document);
            single.Ambiguous = "ИНН не найден — связь акта и счёта-фактуры не подтверждена";
            groups.Add(single);
        }

        foreach (var document in others)
        {
            var group = new DocumentGroup { Key = $"{document.Type}:{document.DocId}" };
            group.Docs.Add(document);
            groups.Add(group);
        }

        var order = new Dictionary<string, int> { ["act"] = 0, ["invoice"] = 1, ["smgs"] = 2 };
        foreach (var group in groups)
            group.Docs.Sort((a, b) => Order(a).CompareTo(Order(b)));

        return groups;

        int Order(DocumentItem d) => order.TryGetValue(d.Type, out var value) ? value : 9;
    }

    private static bool HasRealizationConflict(DocumentItem first, DocumentItem second)
    {
        var left = first.Field("realization");
        var right = second.Field("realization");
        return left.Length > 0 && right.Length > 0 &&
               !string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasContractConflict(IEnumerable<DocumentItem> documents)
    {
        var contracts = documents
            .Select(d => d.Field("contract"))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return contracts.Count > 1;
    }

    /// <summary>Счёт с прямой ссылкой «к акту № ...» и ровно один подходящий акт.</summary>
    private static DocumentItem? FindReferencedAct(DocumentItem invoice, IReadOnlyList<DocumentItem> remaining)
    {
        var match = Regex.Match(invoice.Text, @"(?<![а-яё])акт[^\n]{0,40}?№\s*([0-9]{3,10})", RegexOptions.IgnoreCase);
        if (!match.Success) return null;

        var number = match.Groups[1].Value.TrimStart('0');
        var candidates = remaining
            .Where(d => d.Type == "act")
            .Where(d => d.Field("number").TrimStart('0') == number)
            .ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static string ConflictReason(DocumentItem document, List<string> realizations, int groupSize)
    {
        if (document.Field("realization").Length == 0)
            return realizations.Count > 1
                ? $"номер реализации не найден (у других: {string.Join(", ", realizations)}) — связь не подтверждена"
                : "номер реализации не найден — связь не подтверждена";
        if (realizations.Count > 1)
            return $"разные номера реализации ({string.Join(", ", realizations)}) — связь не подтверждена";
        return groupSize > 1
            ? "неоднозначное соответствие — документы оставлены отдельно"
            : "связь не подтверждена";
    }

    private static string Surname(DocumentItem document)
    {
        var customer = document.Field("customer");
        if (customer.Length == 0) return "";
        var match = Regex.Match(customer, @"[А-ЯЁа-яё\-]+");
        return match.Success ? match.Value.ToLowerInvariant() : "";
    }
}

/// <summary>Поиск дублей: по изображению страницы и по реквизитам.</summary>
public static class DuplicateDetector
{
    public static void Mark(List<DocumentItem> documents)
    {
        var byHash = new Dictionary<string, string>();
        var byKey = new Dictionary<string, DocumentItem>();

        foreach (var document in documents)
        {
            // Хэш по всем страницам: одинаковый титульный лист с разными приложениями — не дубль.
            var hash = HashDocument(document);
            if (hash != null && byHash.TryGetValue(hash, out var firstByHash))
            {
                document.DuplicateOf = firstByHash;
                continue;
            }

            if (hash != null) byHash[hash] = document.DocId;

            var inn = document.Field("inn");
            var number = document.Field("number");
            var date = document.Field("date");
            var customer = document.Field("customer");

            // Логический ключ — только при полных реквизитах: номер без даты или без
            // заказчика/ИНН не доказывает дубль и склеивает разные документы.
            if (document.Type == "unknown" || number.Length == 0) continue;
            if (date.Length == 0) continue;
            if (inn.Length == 0 && customer.Length == 0) continue;

            var key = string.Join("|", document.Type, inn, number, date, customer.ToLowerInvariant());
            if (byKey.TryGetValue(key, out var duplicate))
            {
                // Одинаковые реквизиты при разном числе страниц — скорее разные документы
                // с совпавшей шапкой: такой случай идёт в проверку, а не в дубль.
                if (document.Pages.Count == duplicate.Pages.Count)
                    document.DuplicateOf = duplicate.DocId;
                else
                    document.Issues.Add($"возможный дубль {duplicate.DocId}: разное число страниц");
                continue;
            }

            byKey[key] = document;
        }
    }

    /// <summary>SHA-256 по изображениям всех страниц; null — если файла страницы нет.</summary>
    private static string? HashDocument(DocumentItem document)
    {
        if (document.Pages.Count == 0) return null;
        // У страниц с текстовым слоем картинка не доказательство: она может быть
        // пустой при рендере, и тогда разные документы получили бы один хэш.
        if (document.Pages.Any(page => page.HasTextLayer)) return null;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var page in document.Pages)
            {
                if (string.IsNullOrEmpty(page.ImagePath) || !File.Exists(page.ImagePath)) return null;
                using var stream = File.OpenRead(page.ImagePath);
                var buffer = new byte[81920];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    hash.AppendData(buffer, 0, read);
                hash.AppendData(new[] { (byte)'|' });
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Имена выходных файлов по шаблонам.</summary>
public static class NameBuilder
{
    private static readonly Regex Invalid = new(@"[\\/:*?""<>|\r\n\t]", RegexOptions.Compiled);

    public static string Build(DocumentGroup group, RulesConfig rules)
    {
        var document = Primary(group.Docs);
        var templates = rules.Naming.Templates;
        var template = templates.TryGetValue(document.Type, out var specific)
            ? specific
            : templates.TryGetValue("default", out var fallback) ? fallback : "{type} {number}";

        var values = new Dictionary<string, string>(document.Fields)
        {
            ["type"] = document.Field("title").Length > 0 ? document.Field("title") : document.Type,
            ["customer"] = document.Field("customer").Length > 0 ? document.Field("customer") : "Без заказчика",
        };

        var name = Render(template, values);
        if (name.Length == 0) name = "Документ " + document.DocId;
        return Sanitize(name);
    }

    public static string Render(string template, IReadOnlyDictionary<string, string> values)
    {
        var result = Regex.Replace(template, @"\{(\w+)\}",
            m => values.TryGetValue(m.Groups[1].Value, out var value) ? value : "");
        return Cleanup(result);
    }

    public static string Sanitize(string name)
    {
        name = Invalid.Replace(name, "-");
        name = Regex.Replace(name, @"\s+", " ").Trim(' ', '.');
        name = Regex.Replace(name, @"-{2,}", "-");
        return name[..Math.Min(150, name.Length)];
    }

    private static string Cleanup(string text)
    {
        text = Regex.Replace(text, @"\s+", " ");
        text = Regex.Replace(text, @"(\s*—\s*)+", " — ");
        text = Regex.Replace(text, @"\s+от\s*$", "");
        text = text.Trim(' ', '.', ',', '-', '—');
        return text.Trim();
    }

    private static DocumentItem Primary(IEnumerable<DocumentItem> documents)
    {
        var list = documents.ToList();
        foreach (var type in new[] { "act", "invoice", "smgs" })
        {
            var found = list.FirstOrDefault(d => d.Type == type);
            if (found != null) return found;
        }

        return list[0];
    }

    public static string UniquePath(string folder, string fileName)
    {
        Directory.CreateDirectory(folder);
        var baseName = fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4] : fileName;
        var candidate = Path.Combine(folder, baseName + ".pdf");
        var counter = 2;
        while (File.Exists(candidate))
            candidate = Path.Combine(folder, $"{baseName} ({counter++}).pdf");
        return candidate;
    }
}
