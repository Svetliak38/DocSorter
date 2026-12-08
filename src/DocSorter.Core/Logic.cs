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

        // Тире в заголовке: «Счёт–фактура» и «Счёт—фактура» — тот же тип документа.
        text = text.Replace('\u2013', '-').Replace('\u2014', '-')
                   .Replace('\u2010', '-').Replace('\u2011', '-');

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

        // Тире в заголовке: «Счёт–фактура» и «Счёт—фактура» — тот же тип документа.
        var text = page.Text.Replace('\u2013', '-').Replace('\u2014', '-')
            .Replace('\u2010', '-').Replace('\u2011', '-');

        foreach (var (name, rule) in rules.Types)
        {
            var score = rule.Detect.Where(d => d.Matches(text)).Sum(d => d.Weight);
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
            var acts = docs.Where(d => d.Type == "act").ToList();
            var invoices = docs.Where(d => d.Type == "invoice").ToList();

            // Сначала кандидаты по всем признакам, потом противоречия и однозначность:
            // результат не должен зависеть от порядка проверок и порядка файлов.
            var links = new Dictionary<DocumentItem, DocumentItem>();
            var candidatesByInvoice = new Dictionary<DocumentItem, List<DocumentItem>>();
            var reasons = new Dictionary<DocumentItem, string>();

            foreach (var invoice in invoices)
            {
                var byRealization = acts.Where(a => SameRealization(a, invoice)).ToList();
                var references = FieldExtractor.FindReferences(invoice.Text);
                var byReference = acts
                    .Where(a => a.Field("number").Length > 0 &&
                                references.Contains(a.Field("number").TrimStart('0')))
                    .ToList();
                var union = byRealization.Concat(byReference).Distinct().ToList();
                candidatesByInvoice[invoice] = union;

                if (byRealization.Count > 0 && byReference.Count > 0 && union.Count > 1)
                {
                    reasons[invoice] = "номер реализации и ссылка указывают на разные акты";
                }
                else if (union.Count > 1)
                {
                    reasons[invoice] = "счёт соответствует нескольким актам — связь не подтверждена";
                }
                else if (union.Count == 1)
                {
                    links[invoice] = union[0];
                }
                else
                {
                    reasons[invoice] = invoice.Field("realization").Length == 0
                        ? "номер реализации не найден — связь не подтверждена"
                        : "связь не подтверждена";
                }
            }

            // Претензии на акт считаем по ВСЕМ кандидатам, включая спорные счета:
            // счёт с двумя ссылками тоже претендует, иначе второй счёт заберёт акт.
            var claimed = candidatesByInvoice
                .SelectMany(pair => pair.Value.Select(act => (Act: act, Invoice: pair.Key)))
                .GroupBy(item => item.Act)
                .Where(group => group.Select(item => item.Invoice).Distinct().Count() > 1)
                .Select(group => group.Key)
                .ToHashSet();

            var pairedDocs = new HashSet<DocumentItem>();
            foreach (var pair in links)
            {
                var act = pair.Value;
                var invoice = pair.Key;
                if (claimed.Contains(act))
                {
                    reasons[invoice] = "на акт претендуют несколько счетов — связь не подтверждена";
                    continue;
                }

                if (HasContractConflict(new[] { act, invoice }))
                {
                    reasons[invoice] = "разные договоры — связь не подтверждена";
                    continue;
                }

                if (HasRealizationConflict(act, invoice))
                {
                    reasons[invoice] = "разные номера реализации — связь не подтверждена";
                    continue;
                }

                var deal = new DocumentGroup { Key = $"inn:{innGroup.Key}:deal:{act.DocId}" };
                deal.Docs.Add(act);
                deal.Docs.Add(invoice);
                groups.Add(deal);
                pairedDocs.Add(act);
                pairedDocs.Add(invoice);
            }

            var realizations = docs.Select(d => d.Field("realization"))
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var document in docs.Where(d => !pairedDocs.Contains(d)))
            {
                var single = new DocumentGroup { Key = $"{document.Type}:{document.DocId}" };
                single.Docs.Add(document);
                single.Ambiguous = reasons.TryGetValue(document, out var reason)
                    ? reason
                    : claimed.Contains(document)
                        ? "на акт претендуют несколько счетов — связь не подтверждена"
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

    private static bool SameRealization(DocumentItem first, DocumentItem second)
    {
        var left = first.Field("realization");
        return left.Length > 0 && string.Equals(left, second.Field("realization"), StringComparison.OrdinalIgnoreCase);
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
        var byKey = new Dictionary<string, List<DocumentItem>>();

        foreach (var document in documents)
        {
            // Хэш по всем страницам: одинаковый титульный лист с разными приложениями — не дубль.
            var hash = HashDocument(document);
            if (hash != null && byHash.TryGetValue(hash, out var firstByHash))
            {
                document.DuplicateOf = firstByHash;
                document.Fields["duplicate_reason"] = "по хэшу изображения";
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
            // У СМГС даты в бланке часто нет: при известном КТК номера и отправителя
            // достаточно, чтобы отличить копию от другой накладной.
            if (date.Length == 0 && document.Field("container").Length == 0) continue;
            if (inn.Length == 0 && customer.Length == 0) continue;

            var key = string.Join("|", document.Type, inn, number, date, customer.ToLowerInvariant());
            if (byKey.TryGetValue(key, out var group))
            {
                // В группе могут быть документы с разными КТК: ищем совместимый,
                // а не только первый. Иначе повтор B сравнивался бы с A.
                DocumentItem? duplicate = null;
                foreach (var candidate in group)
                {
                    var containerA = document.Field("container");
                    var containerB = candidate.Field("container");
                    if (containerA.Length > 0 && containerB.Length > 0 &&
                        !string.Equals(containerA, containerB, StringComparison.OrdinalIgnoreCase))
                        continue;

                    duplicate = candidate;
                    break;
                }

                if (duplicate == null)
                {
                    group.Add(document);
                    continue;
                }

                // Одинаковые реквизиты при разном числе страниц — скорее разные документы
                // с совпавшей шапкой: такой случай идёт в проверку, а не в дубль.
                if (document.Pages.Count == duplicate.Pages.Count)
                {
                    document.DuplicateOf = duplicate.DocId;
                    document.Fields["duplicate_reason"] = "по реквизитам";
                }
                else
                    document.Issues.Add($"возможный дубль {duplicate.DocId}: разное число страниц");
                continue;
            }

            byKey[key] = new List<DocumentItem> { document };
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
