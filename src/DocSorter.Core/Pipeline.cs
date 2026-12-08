namespace DocSorter.Core;

public enum OutputMode
{
    Sets,     // комплекты по заказчикам
    Single,   // всё в один PDF
    Pairs,    // делить на пары: основной лист + оборот
    ByCou,    // раскладывать по папкам собственников из реестра
    SortByType, // просто разложить по папкам типов
}

public sealed record PipelineOptions(
    string InputDir,
    string OutputDir,
    bool Split = false,
    bool DryRun = false,
    string? RulesPath = null,
    OutputMode Mode = OutputMode.Sets,
    string? CouPath = null,
    string? ConfirmationsPath = null)
{
    public bool MergeAll => Mode == OutputMode.Single;
}

public sealed record PipelineProgress(string Stage, int Done, int Total, string Message);

/// <summary>Оркестратор: папка со сканами → комплекты, реестр, отчёт.</summary>
public sealed class Pipeline
{
    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Результат", "По заказчикам", "Страницы",
    };

    private static readonly Dictionary<string, string> TypeFolders = new()
    {
        ["act"] = "Акты",
        ["invoice"] = "Счета-фактуры",
        ["smgs"] = "СМГС",
    };

    public string RulesPath { get; set; } = DefaultRulesPath();

    public static string DefaultRulesPath()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "rules.yaml");
        if (File.Exists(local)) return local;

        var current = Path.Combine(Directory.GetCurrentDirectory(), "rules.yaml");
        if (File.Exists(current)) return current;

        // запуск из bin/Debug: поднимаемся к корню решения
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "rules.yaml");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        return local;
    }

    public async Task<PipelineResult> RunAsync(
        PipelineOptions options,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var started = DateTime.UtcNow;

        var rules = RulesConfig.Load(options.RulesPath ?? RulesPath);
        var sourceDir = new DirectoryInfo(options.InputDir);
        if (!sourceDir.Exists) throw new DirectoryNotFoundException($"Нет папки: {options.InputDir}");

        var outputDir = options.OutputDir;
        var result = new PipelineResult { OutputDir = outputDir };
        if (!options.DryRun && !TryPrepareOutput(outputDir, out var outputError))
        {
            var fallback = Path.Combine(AppContext.BaseDirectory, "Результат");
            if (TryPrepareOutput(fallback, out _))
            {
                result.Errors.Add($"Нет прав на «{outputDir}»: {outputError} Сохраняю в «{fallback}».");
                outputDir = fallback;
            }
        }
        result.OutputDir = outputDir;

        var pdfs = EnumeratePdfs(sourceDir, outputDir);
        result.FilesTotal = pdfs.Count;
        // Что стало с каждым исходным PDF: нужно, чтобы ни один файл не пропал из манифеста.
        var perFile = new Dictionary<string, (int Pages, string? Error)>(StringComparer.OrdinalIgnoreCase);

        void AppendMissingFiles(List<ResultItem> items)
        {
            AnnotateSkippedPages(items, perFile);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
                foreach (var document in item.Docs)
                    foreach (var page in document.Pages)
                        used.Add(page.SourcePath);

            foreach (var pdf in pdfs)
            {
                if (used.Contains(pdf)) continue;
                perFile.TryGetValue(pdf, out var info);
                items.Add(new ResultItem
                {
                    Group = new DocumentGroup { Key = "" },
                    FileName = Path.GetFileName(pdf),
                    Status = info.Error != null ? ItemStatus.Error : ItemStatus.Review,
                    Note = info.Error ?? (info.Pages > 0
                        ? "все страницы пустые — документ не собран"
                        : "страниц не найдено"),
                });
            }
        }

        void WriteErrors(PipelineResult res)
        {
            if (res.ManifestPath == null) return;
            var dir = Path.GetDirectoryName(res.ManifestPath);
            if (string.IsNullOrEmpty(dir)) return;
            res.ErrorLogPath = Path.Combine(dir, "errors.log");
            ManifestWriter.WriteErrors(res.ErrorLogPath, res.Errors);
        }
        if (pdfs.Count == 0)
        {
            result.Errors.Add("В папке нет PDF");
            return result;
        }

        var temp = CreateTempDirectory();
        Directory.CreateDirectory(temp);

        try
        {
            var ocr = new OcrService(rules.Ocr, CacheDirectory());
            var allPages = new List<PageRef>();
            var done = 0;

            foreach (var pdf in pdfs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new PipelineProgress("render", done, pdfs.Count, Path.GetFileName(pdf)));
                try
                {
                    var pages = await ocr.ProcessPdfAsync(pdf, temp,
                        new Progress<string>(message => progress?.Report(
                            new PipelineProgress("ocr", done, pdfs.Count, message))), cancellationToken);

                    foreach (var page in pages)
                    {
                        PageClassifier.Classify(page, rules);
                        allPages.Add(page);
                    }

                    perFile[pdf] = (pages.Count, null);
                    done++;
                }
                catch (Exception exception)
                {
                    perFile[pdf] = (0, exception.Message);
                    result.Errors.Add($"{Path.GetFileName(pdf)}: {exception}");
                }
            }

            result.PagesTotal = allPages.Count;
            progress?.Report(new PipelineProgress("extract", 0, allPages.Count, "разбор полей"));

            var documents = DocumentAssembler.Assemble(allPages, options.Split, rules);
            for (var i = 0; i < documents.Count; i++)
            {
                documents[i].DocId = $"D{i + 1:0000}";
                FieldExtractor.Extract(documents[i], rules);
            }

            // Подтверждения КТК оператором: ключ — SHA-256 файла и номер страницы.
            var confirmations = new List<ContainerConfirmation>();
            if (!string.IsNullOrWhiteSpace(options.ConfirmationsPath))
            {
                try
                {
                    confirmations = ContainerConfirmations.Load(options.ConfirmationsPath!);
                }
                catch (Exception exception)
                {
                    result.Errors.Add($"Подтверждения: {exception.Message}");
                }
            }

            if (confirmations.Count > 0)
            {
                var fileHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var document in documents)
                {
                    if (document.Pages.Count == 0) continue;
                    var page = document.Pages[0];
                    if (!fileHashes.TryGetValue(page.SourcePath, out var hash))
                    {
                        hash = Sha256File(page.SourcePath);
                        fileHashes[page.SourcePath] = hash;
                    }

                    var matches = ContainerConfirmations.FindAll(confirmations, hash, page.Index);
                    if (matches.Count == 0) continue;

                    var distinct = matches
                        .Select(item => item.Container)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (distinct.Count > 1)
                    {
                        // Два разных подтверждения на одну страницу: выбор порядка строк
                        // не должен решать, чей это собственник.
                        document.Issues.Add(
                            $"два разных подтверждения КТК для страницы {page.Index}: " +
                            $"{string.Join(", ", distinct)} — не применено");
                        continue;
                    }

                    var confirmation = matches[0];
                    if (!ContainerValidator.IsValid(confirmation.Container))
                    {
                        document.Issues.Add(
                            $"подтверждение отклонено: КТК {confirmation.Container} не проходит контрольную цифру");
                        continue;
                    }

                    var previous = document.Field("container");
                    document.Fields["container"] = confirmation.Container;
                    document.Fields["container_source"] = "подтверждено вручную";
                    document.Fields["container_confirmed"] = confirmation.Container;
                    document.Fields["confirmed_by"] = confirmation.ConfirmedBy;
                    document.Fields["confirmed_at"] = confirmation.ConfirmedAt;
                    // Подтверждение снимает неопределённость: конфликтные замечания
                    // уходят, решение попадает в отчёт отдельной отметкой.
                    document.Issues.RemoveAll(issue => issue == "номер контейнера не найден" ||
                                                       issue == "контейнер не найден" ||
                                                       issue.StartsWith("КТК не подтверждён", StringComparison.Ordinal));
                    document.Fields["container_previous"] = previous;
                }
            }

            DuplicateDetector.Mark(documents);
            var groups = GroupBuilder.Build(documents, rules);
            var items = new List<ResultItem>();
            foreach (var group in groups)
            {
                var item = new ResultItem { Group = group, FileName = NameBuilder.Build(group, rules) };
                ApplyStatus(item, rules);

                // Несколько кандидатов на один ИНН: автоматически не склеиваем.
                if (group.Ambiguous != null)
                {
                    item.Status = ItemStatus.Review;
                    item.Note = group.Ambiguous;
                }

                items.Add(item);
            }

            if (options.Mode == OutputMode.ByCou)
            {
                if (string.IsNullOrWhiteSpace(options.CouPath))
                    throw new InvalidOperationException("Не выбран файл реестр");

                var cou = CouRegistry.Load(options.CouPath!);

                if (!options.DryRun && !TryPrepareOutput(outputDir, out var couAccessError))
                {
                    result.Errors.Add(couAccessError);
                    result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                    return result;
                }

                var couItems = new List<ResultItem>();
                for (var i = 0; i < documents.Count; i++)
                {
                    var document = documents[i];

                    // Дубль не выгружается: он остаётся в отчётах со своим статусом,
                    // а не уходит вторым экземпляром в папку собственника.
                    if (document.DuplicateOf != null)
                    {
                        var duplicateGroup = new DocumentGroup { Key = document.DocId };
                        duplicateGroup.Docs.Add(document);
                        couItems.Add(new ResultItem
                        {
                            Group = duplicateGroup,
                            FileName = NameBuilder.Build(duplicateGroup, rules),
                            Status = ItemStatus.Duplicate,
                            Note = $"дубль {document.DuplicateOf} ({document.Fields.GetValueOrDefault("duplicate_reason", "?")})",
                        });
                        continue;
                    }

                    var container = document.Field("container");
                    var notes = new List<string>();
                    var status = ItemStatus.Ok;
                    var owner = "Не найдено в реестре";

                    // Замечания документа не теряются из-за того, что собственник найден.
                    if (document.Issues.Count > 0)
                    {
                        status = ItemStatus.Review;
                        notes.AddRange(document.Issues);
                    }

                    if (container.Length == 0)
                    {
                        status = ItemStatus.Review;
                        notes.Add("номер контейнера не найден");
                    }
                    else if (cou.Ambiguous.Contains(container))
                    {
                        status = ItemStatus.Review;
                        notes.Add($"в реестре несколько собственников для {container}");
                    }
                    else if (cou.NoOwner.Contains(container))
                    {
                        status = ItemStatus.Review;
                        notes.Add($"в реестре не указан собственник {container}");
                    }
                    else if (!cou.TryGetValue(container, out var found))
                    {
                        status = ItemStatus.Review;
                        notes.Add($"контейнера {container} нет в реестре");
                    }
                    else
                    {
                        owner = found;
                        notes.Add($"собственник: {owner}");
                    }

                    // Имя файла — не доказательство: если в нём другой контейнер, это повод
                    // посмотреть глазами, а не уходить молча в папку по номеру из имени.
                    var sourceName = Path.GetFileName(document.Pages[0].SourcePath).ToUpperInvariant();
                    var nameContainers = System.Text.RegularExpressions.Regex
                        .Matches(sourceName, "[A-Z]{4}[0-9]{7}")
                        .Select(match => match.Value)
                        .Distinct()
                        .ToList();
                    var foreignContainers = nameContainers
                        .Where(name => !string.Equals(name, container, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    // Ручное подтверждение решает спор имени и документа: оператор
                    // уже сверил скан, повторно отправлять в проверку не нужно.
                    if (container.Length > 0 && foreignContainers.Count > 0 &&
                        document.Field("container_confirmed").Length == 0)
                    {
                        status = ItemStatus.Review;
                        notes.Add($"в имени файла {string.Join(", ", foreignContainers)}, в документе {container}");
                    }

                    var containerSource = document.Field("container_source");
                    if (containerSource.Length > 0 && containerSource != "текст")
                        notes.Add($"КТК из: {containerSource}");

                    var confirmed = document.Field("container_confirmed");
                    if (confirmed.Length > 0)
                    {
                        var candidates = document.Field("container_candidates");
                        var mark = $"КТК подтверждён вручную: {confirmed}" +
                                   (candidates.Length > 0 ? $" (кандидаты: {candidates})" : "");
                        var by = document.Field("confirmed_by");
                        var at = document.Field("confirmed_at");
                        if (by.Length > 0 || at.Length > 0)
                            mark += $" — подтвердил: {(by.Length > 0 ? by : "не указан")}" +
                                    $"{(at.Length > 0 ? ", " + at : "")}";
                        notes.Add(mark);
                    }

                    document.Fields["owner"] = owner;

                    var group = new DocumentGroup { Key = document.DocId };
                    group.Docs.Add(document);

                    var item = new ResultItem
                    {
                        Group = group,
                        FileName = NameBuilder.Build(group, rules),
                        Status = status,
                        Note = string.Join("; ", notes),
                    };

                    if (!options.DryRun)
                    {
                        try
                        {
                            var folder = Path.Combine(outputDir, NameBuilder.Sanitize(owner));
                            item.OutputPath = NameBuilder.UniquePath(folder, item.FileName);
                            item.FileName = Path.GetFileName(item.OutputPath);
                            NoteLostText(item, PdfMerger.Merge(new[] { document }, item.OutputPath));
                        }
                        catch (Exception exception)
                        {
                            item.Status = ItemStatus.Error;
                            item.Note = exception.Message;
                            result.Errors.Add($"{item.FileName}: {exception.Message}");
                        }
                    }

                    couItems.Add(item);
                }

                if (!options.DryRun)
                {
                    result.ManifestPath = Path.Combine(outputDir, "manifest.csv");
                    result.ReviewPath = Path.Combine(outputDir, "review.csv");
                    result.RegistryPath = Path.Combine(outputDir, "Реестр.xlsx");
                    AppendMissingFiles(couItems);
                    ManifestWriter.WriteManifest(result.ManifestPath, couItems);
                    WriteErrors(result);
                    ManifestWriter.WriteReview(result.ReviewPath, couItems);
                    ExcelRegistry.Write(result.RegistryPath, couItems, new Dictionary<string, string>
                    {
                        ["files"] = result.FilesTotal.ToString(),
                        ["pages"] = result.PagesTotal.ToString(),
                        ["elapsed"] = (DateTime.UtcNow - started).TotalSeconds.ToString("0.0"),
                        ["finished"] = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                        ["rules"] = Path.GetFileName(rules.SourcePath),
                    });
                }

                result.Items.AddRange(couItems);
                result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                return result;
            }

            if (options.Mode == OutputMode.SortByType)
            {
                if (!options.DryRun && !TryPrepareOutput(outputDir, out var sortAccessError))
                {
                    result.Errors.Add(sortAccessError);
                    result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                    return result;
                }

                var sortFolders = new Dictionary<string, string>
                {
                    ["act"] = "Акты",
                    ["invoice"] = "Счета-фактуры",
                    ["smgs"] = "СМГС",
                    ["gu27"] = "ГУ-27",
                    ["gu2b"] = "ГУ-2б",
                    ["konosament"] = "Коносаменты",
                };

                var sortItems = new List<ResultItem>();
                foreach (var document in documents)
                {
                    var group = new DocumentGroup { Key = document.DocId };
                    group.Docs.Add(document);

                    var item = new ResultItem
                    {
                        Group = group,
                        FileName = NameBuilder.Build(group, rules),
                    };
                    ApplyStatus(item, rules, requireCompletePair: false);

                    if (!options.DryRun && item.Status != ItemStatus.Duplicate)
                    {
                        try
                        {
                            var folderName = sortFolders.TryGetValue(document.Type, out var known)
                                ? known : "Прочее";
                            var folder = Path.Combine(outputDir, folderName);
                            item.OutputPath = NameBuilder.UniquePath(folder, item.FileName);
                            item.FileName = Path.GetFileName(item.OutputPath);
                            NoteLostText(item, PdfMerger.Merge(new[] { document }, item.OutputPath));
                        }
                        catch (Exception exception)
                        {
                            item.Status = ItemStatus.Error;
                            item.Note = exception.Message;
                            result.Errors.Add($"{item.FileName}: {exception.Message}");
                        }
                    }

                    sortItems.Add(item);
                }

                if (!options.DryRun)
                {
                    result.ManifestPath = Path.Combine(outputDir, "manifest.csv");
                    result.ReviewPath = Path.Combine(outputDir, "review.csv");
                    result.RegistryPath = Path.Combine(outputDir, "Реестр.xlsx");
                    AppendMissingFiles(sortItems);
                    ManifestWriter.WriteManifest(result.ManifestPath, sortItems);
                    WriteErrors(result);
                    ManifestWriter.WriteReview(result.ReviewPath, sortItems);
                    ExcelRegistry.Write(result.RegistryPath, sortItems, new Dictionary<string, string>
                    {
                        ["files"] = result.FilesTotal.ToString(),
                        ["pages"] = result.PagesTotal.ToString(),
                        ["elapsed"] = (DateTime.UtcNow - started).TotalSeconds.ToString("0.0"),
                        ["finished"] = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                        ["rules"] = Path.GetFileName(rules.SourcePath),
                    });
                }

                result.Items.AddRange(sortItems);
                result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                return result;
            }

            if (options.Mode == OutputMode.Pairs)
            {
                if (!options.DryRun && !TryPrepareOutput(outputDir, out var pairsAccessError))
                {
                    result.Errors.Add(pairsAccessError);
                    result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                    return result;
                }

                // «Пары»: все страницы, включая короткий оборот и лист со штампом.
                // Порядок — файл за файлом, внутри файла по номеру; внутри файла
                // пары собирает SplitIntoPairs, общий порядок ему уже не важен.
                var pairOrder = pdfs
                    .Select((path, order) => (path, order))
                    .ToDictionary(item => item.path, item => item.order, StringComparer.OrdinalIgnoreCase);

                var pairPages = allPages
                    .OrderBy(p => pairOrder.TryGetValue(p.SourcePath, out var order) ? order : int.MaxValue)
                    .ThenBy(p => p.Index)
                    .ToList();

                var pairItems = new List<ResultItem>();
                var pairNumber = 1;

                foreach (var chunk in SplitIntoPairs(pairPages))
                {
                    var document = new DocumentItem { Type = chunk[0].Type, DocId = $"P{pairNumber:000}" };
                    document.Pages.AddRange(chunk);
                    FieldExtractor.Extract(document, rules);
                    document.Fields["title"] = "СМГС";

                    var group = new DocumentGroup { Key = $"pairs:{pairNumber}" };
                    group.Docs.Add(document);

                    var item = new ResultItem
                    {
                        Group = group,
                        FileName = $"{pairNumber:000} {NameBuilder.Build(group, rules)}",
                        Status = ItemStatus.Ok,
                        Note = chunk.Any(p => p.HasStamp) ? "печать: есть" : "печать: нет",
                    };

                    if (!options.DryRun)
                    {
                        try
                        {
                            item.OutputPath = NameBuilder.UniquePath(outputDir, item.FileName);
                            item.FileName = Path.GetFileName(item.OutputPath);
                            NoteLostText(item, PdfMerger.Merge(new[] { document }, item.OutputPath));
                        }
                        catch (Exception exception)
                        {
                            item.Status = ItemStatus.Error;
                            item.Note = exception.Message;
                            result.Errors.Add($"{item.FileName}: {exception.Message}");
                        }
                    }

                    pairItems.Add(item);
                    pairNumber++;
                }

                if (!options.DryRun)
                {
                    result.ManifestPath = Path.Combine(outputDir, "manifest.csv");
                    result.ReviewPath = Path.Combine(outputDir, "review.csv");
                    result.RegistryPath = Path.Combine(outputDir, "Реестр.xlsx");
                    AppendMissingFiles(pairItems);
                    ManifestWriter.WriteManifest(result.ManifestPath, pairItems);
                    WriteErrors(result);
                    ManifestWriter.WriteReview(result.ReviewPath, pairItems);
                    ExcelRegistry.Write(result.RegistryPath, pairItems, new Dictionary<string, string>
                    {
                        ["files"] = result.FilesTotal.ToString(),
                        ["pages"] = result.PagesTotal.ToString(),
                        ["elapsed"] = (DateTime.UtcNow - started).TotalSeconds.ToString("0.0"),
                        ["finished"] = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                        ["rules"] = Path.GetFileName(rules.SourcePath),
                    });
                }

                result.Items.AddRange(pairItems);
                result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                return result;
            }

            if (options.MergeAll)
            {
                if (!options.DryRun && !TryPrepareOutput(outputDir, out var mergeAccessError))
                {
                    result.Errors.Add(mergeAccessError);
                    result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                    return result;
                }

                // «Один PDF» — все прочитанные страницы, включая пустые и короткие обороты,
                // в исходном порядке: файл за файлом, внутри файла — по номеру страницы.
                var sourceOrder = pdfs
                    .Select((path, order) => (path, order))
                    .ToDictionary(item => item.path, item => item.order, StringComparer.OrdinalIgnoreCase);

                var ordered = allPages
                    .OrderBy(p => sourceOrder.TryGetValue(p.SourcePath, out var order) ? order : int.MaxValue)
                    .ThenBy(p => p.Index)
                    .ToList();

                var single = new DocumentItem { Type = "merged", DocId = "M0001" };
                single.Pages.AddRange(ordered);
                single.Fields["title"] = "Документ";
                single.Fields["number"] = "";
                single.Fields["customer"] = "";
                single.Fields["inn"] = "";
                single.Fields["date"] = "";

                var mergedGroup = new DocumentGroup { Key = "merged" };
                mergedGroup.Docs.Add(single);

                if (!options.DryRun && ordered.Count > 0)
                {
                    Directory.CreateDirectory(outputDir);
                    var fileName = $"Документ_{DateTime.Now:yyyy-MM-dd_HHmm}.pdf";
                    var target = NameBuilder.UniquePath(outputDir, fileName);
                    var mergedLostText = PdfMerger.Merge(new[] { single }, target);

                    var mergedItem = new ResultItem
                    {
                        Group = mergedGroup,
                        FileName = Path.GetFileName(target),
                        Status = ItemStatus.Ok,
                        OutputPath = target,
                        Note = $"страниц: {ordered.Count}",
                    };
                    NoteLostText(mergedItem, mergedLostText);
                    result.Items.Add(mergedItem);
                }

                if (!options.DryRun)
                {
                    result.ManifestPath = Path.Combine(outputDir, "manifest.csv");
                    result.ReviewPath = Path.Combine(outputDir, "review.csv");
                    result.RegistryPath = Path.Combine(outputDir, "Реестр.xlsx");

                    foreach (var document in documents) document.DocId = document.DocId;
                    AppendMissingFiles(result.Items);
                    ManifestWriter.WriteManifest(result.ManifestPath, result.Items);
                    WriteErrors(result);
                    ManifestWriter.WriteReview(result.ReviewPath, result.Items);
                    ExcelRegistry.Write(result.RegistryPath, result.Items, new Dictionary<string, string>
                    {
                        ["files"] = result.FilesTotal.ToString(),
                        ["pages"] = result.PagesTotal.ToString(),
                        ["elapsed"] = (DateTime.UtcNow - started).TotalSeconds.ToString("0.0"),
                        ["finished"] = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                        ["rules"] = Path.GetFileName(rules.SourcePath),
                    });
                }

                result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                return result;
            }

            if (!options.DryRun)
            {
                if (!TryPrepareOutput(outputDir, out var accessError))
                {
                    result.Errors.Add(accessError);
                    result.Items.AddRange(items);
                    result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                    return result;
                }

                if (rules.Output.Structure == "by_type")
                {
                    foreach (var item in items.Where(i => i.Status != ItemStatus.Duplicate))
                    {
                        var live = item.Docs.Where(d => d.DuplicateOf == null).ToList();
                        if (live.Count == 0) continue;
                        try
                        {
                            var folder = Path.Combine(outputDir, TypeFolders.GetValueOrDefault(live[0].Type, "Прочее"));
                            item.OutputPath = NameBuilder.UniquePath(folder, item.FileName);
                            item.FileName = Path.GetFileName(item.OutputPath);
                            NoteLostText(item, PdfMerger.Merge(live, item.OutputPath));
                        }
                        catch (Exception exception)
                        {
                            item.Status = ItemStatus.Error;
                            item.Note = exception.Message;
                            result.Errors.Add($"{item.FileName}: {exception.Message}");
                        }
                    }
                }
                else
                {
                    Directory.CreateDirectory(outputDir);
                    foreach (var item in items.Where(i => i.Status != ItemStatus.Duplicate))
                    {
                        var live = item.Docs.Where(d => d.DuplicateOf == null).ToList();
                        if (live.Count == 0) continue;
                        try
                        {
                            item.OutputPath = NameBuilder.UniquePath(outputDir, item.FileName);
                            item.FileName = Path.GetFileName(item.OutputPath);
                            NoteLostText(item, PdfMerger.Merge(live, item.OutputPath));
                        }
                        catch (Exception exception)
                        {
                            item.Status = ItemStatus.Error;
                            item.Note = exception.Message;
                            result.Errors.Add($"{item.FileName}: {exception.Message}");
                        }
                    }
                }

                result.ManifestPath = Path.Combine(outputDir, "manifest.csv");
                result.ReviewPath = Path.Combine(outputDir, "review.csv");
                result.RegistryPath = Path.Combine(outputDir, "Реестр.xlsx");

                AppendMissingFiles(items);
                    ManifestWriter.WriteManifest(result.ManifestPath, items);
                    WriteErrors(result);
                ManifestWriter.WriteReview(result.ReviewPath, items);
                ExcelRegistry.Write(result.RegistryPath, items, new Dictionary<string, string>
                {
                    ["files"] = result.FilesTotal.ToString(),
                    ["pages"] = result.PagesTotal.ToString(),
                    ["elapsed"] = (DateTime.UtcNow - started).TotalSeconds.ToString("0.0"),
                    ["finished"] = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                    ["rules"] = Path.GetFileName(rules.SourcePath),
                });
            }

            result.Items.AddRange(items);
            result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
            return result;
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception)
            {
                // временная папка не критична
            }
        }
    }


    /// <summary>
    /// Если исходную страницу с текстом не удалось импортировать, это видно в отчёте:
    /// «готово» с потерянным поисковым текстом молча не ставится.
    /// </summary>
    private static string Sha256File(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static void NoteLostText(ResultItem item, IReadOnlyList<PageRef> lost)
    {
        if (lost.Count == 0) return;
        if (item.Status == ItemStatus.Ok) item.Status = ItemStatus.Review;
        var note = $"текстовый слой не сохранён: {lost.Count} стр.";
        item.Note = item.Note.Length > 0 ? item.Note + "; " + note : note;
    }

    /// <summary>
    /// Страницы, отброшенные как пустые (OCR-текст короче 20 символов), оставляют
    /// след в манифесте: «пропущено пустых страниц: N», а не тихое исчезновение.
    /// </summary>
    public static void AnnotateSkippedPages(
        List<ResultItem> items,
        IReadOnlyDictionary<string, (int Pages, string? Error)> perFile)
    {
        var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
            foreach (var document in item.Docs)
                foreach (var page in document.Pages)
                    used[page.SourcePath] = used.TryGetValue(page.SourcePath, out var count) ? count + 1 : 1;

        var annotated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            foreach (var source in item.Docs
                         .SelectMany(d => d.Pages.Select(p => p.SourcePath))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!perFile.TryGetValue(source, out var info)) continue;
                if (!used.TryGetValue(source, out var usedPages)) continue;
                var skipped = info.Pages - usedPages;
                if (skipped <= 0 || !annotated.Add(source)) continue;
                item.Note = item.Note.Length > 0
                    ? item.Note + $"; пропущено пустых страниц: {skipped}"
                    : $"пропущено пустых страниц: {skipped}";
            }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex TitleMarker =
        new(@"оригинал\w*\s*накладн", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Делит страницы на пары «основной лист + оборот». Новая пара начинается там,
    /// где снова встречается «Оригинал накладной»; если маркеров нет — по 2 страницы.
    /// </summary>
    public static List<List<PageRef>> SplitIntoPairs(IReadOnlyList<PageRef> pages)
    {
        // Пары собираются внутри одного исходного PDF: при равном времени изменения
        // файлов общий порядок может быть A1, B1, A2, B2 — склеивать их нельзя.
        var result = new List<List<PageRef>>();
        foreach (var source in pages.Select(p => p.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var sourcePages = pages
                .Where(p => string.Equals(p.SourcePath, source, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Index)
                .ToList();
            result.AddRange(SplitOneSourceIntoPairs(sourcePages));
        }

        return result;
    }

    private static List<List<PageRef>> SplitOneSourceIntoPairs(IReadOnlyList<PageRef> pages)
    {
        var groups = new List<List<PageRef>>();
        var current = new List<PageRef>();
        var markers = 0;

        foreach (var page in pages)
        {
            var hasMarker = TitleMarker.IsMatch(page.Text);
            if (hasMarker) markers++;
            if (hasMarker && current.Count > 0)
            {
                groups.Add(current);
                current = new List<PageRef>();
            }

            current.Add(page);
        }

        if (current.Count > 0) groups.Add(current);

        // ни одного маркера — работаем как раньше, по две страницы
        if (markers == 0)
        {
            groups.Clear();
            for (var start = 0; start < pages.Count; start += 2)
                groups.Add(pages.Skip(start).Take(2).ToList());
            return groups;
        }

        // страховка: если маркер не сработал, режем слишком длинные группы по две
        var result = new List<List<PageRef>>();
        foreach (var group in groups)
        {
            if (group.Count <= 2)
            {
                result.Add(group);
                continue;
            }

            for (var start = 0; start < group.Count; start += 2)
                result.Add(group.Skip(start).Take(2).ToList());
        }

        return result;
    }

    private static void ApplyStatus(ResultItem item, RulesConfig rules, bool requireCompletePair = true)
    {
        var pairs = rules.Grouping.Pairs;
        var live = item.Docs.Where(d => d.DuplicateOf == null).ToList();
        var duplicates = item.Docs.Where(d => d.DuplicateOf != null).ToList();
        var present = live.Select(d => d.Type).ToHashSet();

        if (live.Count == 0)
        {
            item.Status = ItemStatus.Duplicate;
            item.Note = "дубль: " + duplicates[0].DuplicateOf;
            return;
        }

        if (requireCompletePair && pairs.Any(present.Contains) && !pairs.All(present.Contains))
        {
            item.Status = ItemStatus.Incomplete;
            item.Note = "нет: " + string.Join(", ", pairs.Except(present));
        }
        else if (live.Any(d => d.Issues.Count > 0))
        {
            item.Status = ItemStatus.Review;
            item.Note = string.Join("; ", live.SelectMany(d => d.Issues).Distinct());
        }
        else
        {
            item.Status = ItemStatus.Ok;
        }

        if (duplicates.Count > 0)
        {
            var suffix = "лишний дубль: " + duplicates[0].DuplicateOf;
            item.Note = item.Note.Length > 0 ? item.Note + "; " + suffix : suffix;
        }
    }

    private static List<string> EnumeratePdfs(DirectoryInfo sourceDir, string outputDir)
    {
        var result = new List<string>();

        // пропускаем результаты, только если папка результата лежит ВНУТРИ исходной;
        // если она родитель (или совпадает), иначе отбросили бы все файлы
        var outputNested = outputDir.Length > sourceDir.FullName.Length &&
                           outputDir.StartsWith(sourceDir.FullName + Path.DirectorySeparatorChar,
                               StringComparison.OrdinalIgnoreCase);

        foreach (var file in sourceDir.EnumerateFiles("*.pdf", SearchOption.AllDirectories))
        {
            if (outputNested && file.FullName.StartsWith(outputDir, StringComparison.OrdinalIgnoreCase)) continue;

            var relative = Path.GetRelativePath(sourceDir.FullName, file.FullName);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            if (parts.Take(parts.Length - 1).Any(p => SkipFolders.Contains(p))) continue;

            result.Add(file.FullName);
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>Проверяет, что в папку можно писать, и создаёт её при необходимости.</summary>
    public static bool TryPrepareOutput(string path, out string error)
    {
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".docsort-write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            error = "";
            return true;
        }
        catch (Exception exception)
        {
            error = $"Нет прав на запись в папку «{path}»: {exception.Message}. " +
                    "Обычно это Smart App Control или антивирус: неподписанной программе " +
                    "запрещена запись в «Документы», «Изображения» и на «Рабочий стол». " +
                    "Выберите папку вне этих мест — например, рядом с программой или на диске D:.";
            return false;
        }
    }

    private static string CreateTempDirectory()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSorter", "temp"),
            Path.Combine(Environment.CurrentDirectory, ".docsort-temp"),
            Path.Combine(Path.GetTempPath(), "DocSorter"),
        };

        foreach (var root in candidates)
        {
            try
            {
                Directory.CreateDirectory(root);
                var path = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(path);
                return path;
            }
            catch (Exception)
            {
                // пробуем следующую папку
            }
        }

        throw new IOException("Не удалось создать временную папку");
    }

    private static string CacheDirectory()
    {
        // Переопределение нужно для стендов и переносимого режима: кэш не обязан
        // лежать в профиле пользователя.
        var custom = Environment.GetEnvironmentVariable("DOCSORTER_CACHE_DIR");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            Directory.CreateDirectory(custom);
            return custom;
        }

        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var path = Path.Combine(baseDir, "DocSorter", "ocr-cache");
        Directory.CreateDirectory(path);
        return path;
    }
}
