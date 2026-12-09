using System.IO;
using DocSorter.Core;
using DocSorter.Core.RegistryReview;

var argv = Environment.GetCommandLineArgs().Skip(1).ToList();

AppDomain.CurrentDomain.UnhandledException += (_, args) =>
    Console.Error.WriteLine("Необработанная ошибка: " + args.ExceptionObject);

if (argv.Contains("--selftest"))
{
    var (passed, failed) = SelfTest.Run();
    foreach (var failure in failed) Console.WriteLine("FAIL: " + failure);
    Console.WriteLine($"Пройдено: {passed}, провалено: {failed.Count}");
    return failed.Count == 0 ? 0 : 1;
}

if (argv.Count == 0 || argv.Contains("--help") || argv.Contains("-h"))
{
    Console.WriteLine("""
    DocSorter — сортировка PDF-документов.

    Использование:
      DocSorter.Cli <папка> [--out <папка>] [--split] [--dry-run] [--rules <файл>]

      --out       папка-приёмник (по умолчанию <папка>\Результат)
      --split     делить один PDF на несколько документов
      --dry-run   только показать, что получится
      --single    склеить все страницы в один PDF
      --pairs     делить на пары: основной лист + оборот
      --sort      разложить по папкам типов документов
      --by-cou    раскладывать по папкам собственников из реестра (нужен --cou)
      --cou       путь к файлу реестр (xlsx или csv)
      --cou       путь к файлу реестр (xlsx или csv)
      --confirm   файл подтверждений КТК (CSV: filename;sha256;page;container;confirmed_by;confirmed_at)
      --cou-check проверить чтение реестр: сколько записей и примеры
      --dump-text распечатать OCR-текст PDF для отладки
      --rules     путь к rules.yaml
    """);
    return 0;
}

string? Option(params string[] names)
{
    foreach (var name in names)
    {
        var index = argv.IndexOf(name);
        if (index >= 0 && index + 1 < argv.Count) return argv[index + 1];
    }

    return null;
}

var dumpTarget = Option("--dump-text");
if (dumpTarget != null)
{
    var dumpRules = RulesConfig.Load(Option("--rules") ?? Pipeline.DefaultRulesPath());
    var dumpCache = Path.Combine(AppContext.BaseDirectory, ".docsort-dump");
    Directory.CreateDirectory(dumpCache);
    var dumpOcr = new OcrService(dumpRules.Ocr, dumpCache);
    var dumpPages = await dumpOcr.ProcessPdfAsync(dumpTarget, dumpCache);
    foreach (var page in dumpPages)
    {
        Console.WriteLine($"--- страница {page.Index}, тип {page.Type}, поворот {page.Angle}");
        Console.WriteLine(page.Text);
        Console.WriteLine($"[container] {ContainerValidator.Find(page.Text, dumpTarget)}");
    }
    return 0;
}

if (argv.Contains("--registry-fill"))
{
    try
    {

        var fillInput = Option("--in");
        var fillBook = Option("--cou");
        if (fillInput == null || fillBook == null)
        {
            Console.WriteLine("Использование: DocSorter.Cli --registry-fill --in <папка> --cou <реестр.xlsx> [--sheet <лист>] [--out <папка>] [--split] [--write]");
            return 1;
        }

        var fillOut = Option("--out") ?? Path.Combine(fillInput, "Реестр-сверка");
        var write = argv.Contains("--write");
        var fillRules = Option("--rules");
        var fillPipeline = new Pipeline();
        if (fillRules != null) fillPipeline.RulesPath = fillRules;
        var fillResult = await fillPipeline.RunAsync(
            new PipelineOptions(fillInput, fillOut, argv.Contains("--split"), !write,
                fillRules, OutputMode.SortByType, null, null), null);

        var batch = RegistryBatch.From(fillResult);
        var sheets = Reconciliation.ListSheets(fillBook);
        var sheetName = Option("--sheet");
        var sheet = sheetName == null
            ? sheets[0]
            : sheets.FirstOrDefault(item => item.Name == sheetName)
              ?? throw new InvalidOperationException($"Лист {sheetName} не найден: {string.Join(", ", sheets.Select(s => s.Name))}");
        var rows = Reconciliation.ReadRegistry(fillBook, sheet);
        var proposals = Reconciliation.Match(rows, batch.Documents);

        Directory.CreateDirectory(fillOut);
        var path = Path.Combine(fillOut, "proposals-fuzzy.json");
        var json = System.Text.Json.JsonSerializer.Serialize(
            proposals.Select(item => new
            {
                address = item.IsDisplayOnly ? null : item.Row?.Address,
                container = item.Evidence.Container,
                readContainer = item.ReadContainer ?? item.Evidence.Container,
                registryContainer = item.Row?.Container,
                fuzzyDistance = item.FuzzyDistance,
                displayOnly = item.IsDisplayOnly,
                suggestedAddress = item.IsDisplayOnly ? item.Row?.Address : null,
                number = item.Evidence.Number,
                status = item.Status,
                reason = item.Reason,
                source = item.Evidence.Source,
            }),
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        File.WriteAllText(path, json);

        if (argv.Contains("--phase2"))
    {
        var phase2Rules = RulesConfig.Load(Option("--rules") ?? Pipeline.DefaultRulesPath());
        if (phase2Rules.Vision.Models.Count == 0)
            Console.WriteLine("Фаза 2: в rules.yaml нет vision.models — пропуск.");
        else
        {
            var containerRows = rows
                .GroupBy(row => row.Container.Trim().ToUpperInvariant())
                .ToDictionary(group => group.Key, group => group.First().Address);
            var phase2 = new List<object>();
            int resolved = 0, mismatch = 0, unknown = 0;
            foreach (var proposal in proposals.Where(item => (item.Status == Reconciliation.Unmatched || item.IsDisplayOnly)
                                                       && !Reconciliation.LooksLikeDate(item.Evidence.Number)))
            {
                var file = (proposal.Evidence.Source ?? "").Split(',')[0].Trim();
                var pdf = Path.Combine(fillInput, file);
                var png = File.Exists(pdf) ? OcrService.RenderCropPng(pdf, 0, 0, 400) : Array.Empty<byte>();
                var (code, agree, asked) = png.Length > 0
                    ? VisionReader.Consensus(phase2Rules.Vision, png)
                    : ("", 0, 0);
                var valid = code.Length > 0 && ContainerValidator.IsValid(code);
                var known = valid && containerRows.ContainsKey(code);
                var status = known ? "resolved" : valid ? "data-mismatch" : "unknown";
                if (known) resolved++;
                else if (valid) mismatch++;
                else unknown++;
                phase2.Add(new
                {
                    source = proposal.Evidence.Source,
                    number = proposal.Evidence.Number,
                    readContainer = code,
                    visionAgreement = agree,
                    visionAsked = asked,
                    status,
                    suggestedAddress = known ? containerRows[code] : null,
                    originalStatus = proposal.Status,
                });
            }
            var phase2Path = Path.Combine(fillOut, "proposals-phase2.json");
            File.WriteAllText(phase2Path, System.Text.Json.JsonSerializer.Serialize(phase2,
                new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
            Console.WriteLine($"фаза 2: {phase2.Count}; resolved: {resolved}, data-mismatch: {mismatch}, unknown: {unknown}");
            Console.WriteLine($"фаза 2 json: {phase2Path}");
        }
    }

    Console.WriteLine($"документов: {fillResult.Items.Count}, к сверке: {batch.Documents.Length}, пропущено: {batch.Skipped}");
        Console.WriteLine($"строк реестра: {rows.Count}, лист: {sheet.Name}");
        foreach (var status in proposals.GroupBy(item => item.Status).OrderByDescending(group => group.Count()))
            Console.WriteLine($"  {status.Key}: {status.Count()}");
        Console.WriteLine($"предложения: {path}");
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine("Ошибка сверки: " + error.Message);
        return 1;
    }
}

var input = argv[0];
var output = Option("--out", "-o") ?? Path.Combine(input, "Результат");
var split = argv.Contains("--split");
var dryRun = argv.Contains("--dry-run");
var rulesPath = Option("--rules");
if (argv.Contains("--check-folder"))
{
    var folder = Option("--check-folder");
    if (folder == null) { Console.WriteLine("Укажите путь"); return 1; }
    var ok = Pipeline.TryPrepareOutput(folder, out var error);
    Console.WriteLine(ok ? "OK: запись разрешена" : "FAIL: " + error);
    Console.WriteLine($"пользователь: {Environment.UserName}");
    return ok ? 0 : 1;
}

if (argv.Contains("--cou-check"))
{
    var checkPath = Option("--cou");
    if (checkPath == null)
    {
        Console.WriteLine("Укажите файл: --cou-check --cou <реестр.xlsx>");
        return 1;
    }

    var map = CouRegistry.Load(checkPath);
    Console.WriteLine($"Записей в реестре: {map.Count}");
    foreach (var pair in map.Owners.Take(5)) Console.WriteLine($"  {pair.Key} -> {pair.Value}");
    Console.WriteLine($"Собственников: {map.Owners.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count()}");
    if (map.Ambiguous.Count > 0)
        Console.WriteLine($"Спорных контейнеров (разные собственники): {map.Ambiguous.Count}: " +
                          string.Join(", ", map.Ambiguous.Take(5)));
    if (map.NoOwner.Count > 0)
        Console.WriteLine($"Контейнеров без собственника: {map.NoOwner.Count}: " +
                          string.Join(", ", map.NoOwner.Take(5)));
    foreach (var warning in map.Warnings) Console.WriteLine("Предупреждение: " + warning);
    return 0;
}

var couPath = Option("--cou");
var confirmPath = Option("--confirm");
var mode = argv.Contains("--sort") ? OutputMode.SortByType
    : argv.Contains("--by-cou") ? OutputMode.ByCou
    : argv.Contains("--pairs") ? OutputMode.Pairs
    : argv.Contains("--single") ? OutputMode.Single
    : OutputMode.Sets;

var pipeline = new Pipeline();
if (rulesPath != null) pipeline.RulesPath = rulesPath;

var progress = new Progress<PipelineProgress>(p =>
    Console.WriteLine($"[{p.Stage}] {p.Done}/{p.Total} {p.Message}"));

try
{
    var result = await pipeline.RunAsync(
        new PipelineOptions(input, output, split, dryRun, rulesPath, mode, couPath, confirmPath), progress);

    Console.WriteLine();
    Console.WriteLine($"Файлов: {result.FilesTotal}, страниц: {result.PagesTotal}, документов: {result.Items.Count}");
    foreach (var status in Enum.GetValues<ItemStatus>())
    {
        var count = result.Count(status);
        if (count > 0) Console.WriteLine($"  {status}: {count}");
    }

    if (dryRun)
    {
        Console.WriteLine();
        Console.WriteLine("Что получится:");
        foreach (var item in result.Items)
        {
            var document = item.Docs.FirstOrDefault();
            Console.WriteLine(document == null
                ? $"  [{item.Status,-10}] {item.FileName} | — | {item.Note}"
                : $"  [{item.Status,-10}] {item.FileName} | {document.Type} | " +
                  $"{document.Field("customer")} | {document.Field("number")} | {document.Field("date")}");
        }
    }

    foreach (var error in result.Errors) Console.WriteLine($"Ошибка: {error}");

    if (!dryRun)
    {
        Console.WriteLine();
        Console.WriteLine($"Результат: {result.OutputDir}");
        Console.WriteLine($"Реестр:    {result.RegistryPath}");
    }

    Console.WriteLine($"Время: {result.ElapsedSeconds:0.0} с");
    return result.Errors.Count > 0 ? 1 : 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Ошибка: {exception}");
    return 1;
}
