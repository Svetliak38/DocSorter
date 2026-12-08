namespace DocSorter.Core;

/// <summary>Самопроверка ядра без тестового раннера (используется в CI и по кнопке).</summary>
public static class SelfTest
{
    public static (int Passed, List<string> Failed) Run()
    {
        var failed = new List<string>();
        var passed = 0;

        void Check(string name, bool condition)
        {
            if (condition) passed++;
            else failed.Add(name);
        }

        // ИНН
        Check("ИНН 10 цифр", InnValidator.IsValid("3808049193"));
        Check("ИНН 12 цифр", InnValidator.IsValid("370254623379"));
        Check("ИНН с ошибкой", !InnValidator.IsValid("370254623378"));
        Check("ИНН неверной длины", !InnValidator.IsValid("12345"));
        Check("ИНН исполнителя пропускается",
            InnValidator.Find("ИНН 3808049193 и ИНН 370254623379", "3808049193") == "370254623379");

        // Даты
        Check("дата цифрами", Dates.Normalize("07.12.2026") == "07.12.2026");
        Check("дата словами", Dates.Normalize("7 декабря 2026") == "07.12.2026");
        Check("дата с «г.»", Dates.Normalize("7 декабря 2026 г.") == "07.12.2026");

        const string act = "Акт N2 ООГУ-ООО944 от 7 декабря 2026 г.\nоб оказании услуг";
        Check("дата из акта", FieldExtractor.FindDate(act, "act", null) == "07.12.2026");

        var actRule = new DocTypeRule
        {
            Title = "Акт",
            Number = new List<string>
            {
                @"акт\s*(?:№|N[^\s]{0,2})?\s*[А-ЯЁA-Z]{0,8}[-–—]?\s*([0-9ООЗ](?:[0-9ООЗ\s]{2,11}))",
            },
        };
        Check("номер акта с префиксом", FieldExtractor.FindNumber(act, "act", actRule) == "000944");
        Check("номер с пробелом внутри",
            FieldExtractor.FindNumber("Акт N2 ООГУ-ООО9 35 от 7 декабря 2026 г.", "act", actRule) == "000935");
        Check("нет номера", FieldExtractor.FindNumber("просто текст", "act", actRule) == "");
        Check("номер акта из чистого текста",
            FieldExtractor.FindNumber("Акт № 123 от 07.12.2026", "act", actRule) == "123");
        Check("одиночная З в номере не теряется",
            FieldExtractor.FindNumber("Акт № 12 З от 07.12.2026", "act", actRule) == "123");
        Check("номер реализации извлекается",
            FieldExtractor.FindRealization("Реализация № 1001 от 01.12.2026") == "1001");
        Check("фраза без номера не даёт реализацию",
            FieldExtractor.FindRealization("реализация услуг по договору") == "");
        Check("номер счёта-фактуры с ведущими нулями",
            FieldExtractor.FindNumber("Счёт-фактура № 00000365 от 26.12.2011", "invoice", null) == "00000365");
        var rulesFile = FindRulesFile();
        if (rulesFile != null)
        {
            var fullRules = RulesConfig.Load(rulesFile);
            fullRules.Types.TryGetValue("invoice", out var invoiceRule);
            Check("счёт-фактура с длинным тире распознаётся как счёт-фактура",
                PageClassifier.ClassifyText(
                    "Счёт—фактура № 0000124 от 01.12.2026 Покупатель ООО Ромашка ИНН 370254623379",
                    fullRules.Types) == "invoice");
            Check("номер счёта-фактуры с длинным тире",
                FieldExtractor.FindNumber("Счёт–фактура № 0000123 от 01.12.2026", "invoice", invoiceRule) == "0000123");
            Check("латинская O в номере счёта-фактуры",
                FieldExtractor.FindNumber("Счёт-фактура № 000O0365 от 01.12.2026", "invoice", invoiceRule) == "00000365");

            fullRules.Types.TryGetValue("smgs", out var smgsRule);
            Check("СМГС: только номер вагона — номер отправки пустой",
                FieldExtractor.FindNumber("Оригинал накладной 7 Вагон 12345678 8 Вагон предоставлен",
                    "smgs", smgsRule, new[] { "12345678" }) == "");
            Check("СМГС: после исключённого вагона берётся следующий кандидат",
                FieldExtractor.FindNumber("7 Вагон 12345678 29 37981100", "smgs", smgsRule,
                    new[] { "12345678" }) == "37981100");
        }
        else
        {
            Check("rules.yaml найден для проверок классификации и номеров", false);
        }

        Check("номер счёта с длинным тире и вторым №",
            FieldExtractor.FindNumber("Счёт—фактура № 0000123 от 01.12.2026 № 999999",
                "invoice", null) == "0000123");
        Check("захват из одних букв не номер",
            FieldExtractor.FindNumber("Счёт-фактура ООО от 01.12.2026", "invoice", null) == "");

        DocumentItem MakeSmgs(string id, string container)
        {
            var item = new DocumentItem { Type = "smgs", DocId = id };
            item.Fields["number"] = "11112222";
            item.Fields["date"] = "01.12.2026";
            item.Fields["customer"] = "ООО Тест";
            item.Fields["container"] = container;
            item.Pages.Add(new PageRef { SourcePath = id + ".pdf", Index = 1 });
            return item;
        }

        var smgsA = MakeSmgs("dupA", "CICU1753915");
        var smgsB = MakeSmgs("dupB", "CULU6191153");
        DuplicateDetector.Mark(new List<DocumentItem> { smgsA, smgsB });
        Check("одинаковый номер отправки при разных КТК — не дубль", smgsB.DuplicateOf == null);

        var smgsC = MakeSmgs("dupC", "CICU1753915");
        var smgsD = MakeSmgs("dupD", "CICU1753915");
        DuplicateDetector.Mark(new List<DocumentItem> { smgsC, smgsD });
        Check("одинаковые реквизиты и КТК — дубль", smgsD.DuplicateOf == smgsC.DocId);

        // A → B → повтор B: третий должен ссылаться на B, а не на A.
        var seqA = MakeSmgs("seqA", "CICU1753915");
        var seqB = MakeSmgs("seqB", "CULU6191153");
        var seqB2 = MakeSmgs("seqB2", "CULU6191153");
        DuplicateDetector.Mark(new List<DocumentItem> { seqA, seqB, seqB2 });
        Check("A, B, повтор B: повтор ссылается на B", seqB2.DuplicateOf == "seqB");
        Check("A, B, повтор B: A и B не дубли", seqA.DuplicateOf == null && seqB.DuplicateOf == null);

        var revB = MakeSmgs("revB", "CULU6191153");
        var revA = MakeSmgs("revA", "CICU1753915");
        var revA2 = MakeSmgs("revA2", "CICU1753915");
        DuplicateDetector.Mark(new List<DocumentItem> { revB, revA, revA2 });
        Check("B, A, повтор A: повтор ссылается на A", revA2.DuplicateOf == "revA");

        // Девятизначный захват вне поля 29 не должен стать номером отправки.
        var zoneDoc = new DocumentItem { Type = "smgs", DocId = "zone9" };
        var zonePage = new PageRef
        {
            SourcePath = "zone9.pdf",
            Index = 1,
            Text = "Оригинал накладной 29 Отправка № 123456789",
            ImageWidth = 2550,
            ImageHeight = 3606,
        };
        zonePage.Words.Add(new OcrWord { Text = "123456789", X = 300, Y = 2100, Width = 250, Height = 40 });
        zoneDoc.Pages.Add(zonePage);
        var zoneRulesFile = FindRulesFile();
        if (zoneRulesFile != null)
        {
            FieldExtractor.Extract(zoneDoc, RulesConfig.Load(zoneRulesFile));
            Check("девятизначное число вне поля 29 не становится отправкой",
                zoneDoc.Field("number") == "");
        }
        else
        {
            Check("правила для проверки зоны поля 29", false);
        }

        // Имена
        var values = new Dictionary<string, string>
        {
            ["customer"] = "Иванов Иван Иванович",
            ["number"] = "000123",
            ["date"] = "07.12.2026",
        };
        Check("шаблон имени",
            NameBuilder.Render("{customer} — Акт {number} от {date}", values) ==
            "Иванов Иван Иванович — Акт 000123 от 07.12.2026");
        values["date"] = "";
        Check("пустая дата убирается",
            NameBuilder.Render("{customer} — Акт {number} от {date}", values) ==
            "Иванов Иван Иванович — Акт 000123");
        Check("запрещённые символы",
            !NameBuilder.Sanitize("Иванов: \"тест\" / файл").Contains(':') &&
            !NameBuilder.Sanitize("a/b").Contains('/'));

        // Группировка
        var rules = new RulesConfig { Grouping = new GroupingSettings() };
        var docAct = new DocumentItem { Type = "act", DocId = "1" };
        docAct.Fields["inn"] = "370254623379";
        docAct.Fields["number"] = "1";
        var docInvoice = new DocumentItem { Type = "invoice", DocId = "2" };
        docInvoice.Fields["inn"] = "370254623379";
        docInvoice.Fields["number"] = "2";

        var unconfirmed = GroupBuilder.Build(new List<DocumentItem> { docAct, docInvoice }, rules);
        Check("без номера реализации не склеиваем",
            unconfirmed.Count == 2 && unconfirmed.All(g => g.Ambiguous != null));

        docAct.Fields["realization"] = "1001";
        docInvoice.Fields["realization"] = "1001";
        var confirmed = GroupBuilder.Build(new List<DocumentItem> { docAct, docInvoice }, rules);
        Check("общий номер реализации склеивает", confirmed.Count == 1 && confirmed[0].Docs.Count == 2);

        var smgs1 = new DocumentItem { Type = "smgs", DocId = "3" };
        var smgs2 = new DocumentItem { Type = "smgs", DocId = "4" };
        var separate = GroupBuilder.Build(new List<DocumentItem> { smgs1, smgs2 }, rules);
        Check("разные типы отдельно", separate.Count == 2);

        Check("вагон из текста",
            FieldExtractor.FindWagon("Сведения о вагоне: № вагона 12345678") == "12345678");

        Check("нет вагона", FieldExtractor.FindWagon("просто текст") == "");

        var gu27 = new DocTypeRule
        {
            Title = "ГУ-27",
            MinScore = 5,
            Detect = new List<DetectionRule> { new() { Pattern = "гу[-\\s]?27", Weight = 6 } },
        };
        var gu27Text = "ОРИГИНАЛ ТРАНСПОРТНОЙ ЖЕЛЕЗНОДОРОЖНОЙ НАКЛАДНОЙ ГУ-27\n" +
                       "Станция отправления Москва-Товарная\n" +
                       "Накладная № 12345678\nГрузоотправитель ООО Ромашка";
        Check("ГУ-27 распознан как тип",
            PageClassifier.ClassifyText(gu27Text, new Dictionary<string, DocTypeRule> { ["gu27"] = gu27 }) == "gu27");

        Check("контейнер с латинской l", ContainerValidator.Find("ClCU1700643P - 45G1(30)", "x.pdf") == "CICU1700643");
        Check("контейнер кириллицей", ContainerValidator.Find("СIСИ1700670Р - 45G1", "x.pdf") == "CICU1700670");
        Check("контейнер с пробелом", ContainerValidator.Find("контейнер CICU 1753915", "x.pdf") == "CICU1753915");

        // Граница исходного PDF (ревью 08.12.2026: Logic.cs, Assemble)
        PageRef P(string src, int index, string type = "act") => new()
        {
            SourcePath = src,
            Index = index,
            Text = "Акт об оказании услуг",
            Type = type,
        };
        var emptyRules = new RulesConfig();
        var twoPdfs = DocumentAssembler.Assemble(
            new[] { P(@"C:\in\a.pdf", 1), P(@"C:\in\b.pdf", 1) }, true, emptyRules);
        Check("страницы разных PDF не склеиваются", twoPdfs.Count == 2);
        var onePdf = DocumentAssembler.Assemble(
            new[] { P(@"C:\in\a.pdf", 1), P(@"C:\in\a.pdf", 2) }, true, emptyRules);
        Check("страницы одного PDF остаются вместе", onePdf.Count == 1 && onePdf[0].Pages.Count == 2);

        // «Не потерять ни одного файла»: строка в манифесте даже без документа (ревью 08.12.2026)
        var tmpDir = Path.Combine(AppContext.BaseDirectory, "selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tmpDir);
            var lostItem = new ResultItem
            {
                Group = new DocumentGroup { Key = "" },
                FileName = "broken.pdf",
                Status = ItemStatus.Error,
                Note = "encrypted",
            };
            var manifestPath = Path.Combine(tmpDir, "manifest.csv");
            ManifestWriter.WriteManifest(manifestPath, new[] { lostItem });
            var manifestLines = File.ReadAllLines(manifestPath);
            Check("файл без документа попадает в манифест",
                manifestLines.Length == 2 && manifestLines[1].Contains("broken.pdf") && manifestLines[1].Contains("Error"));

            var reviewPath = Path.Combine(tmpDir, "review.csv");
            ManifestWriter.WriteReview(reviewPath, new[] { lostItem });
            Check("файл с ошибкой попадает в очередь проверки",
                File.ReadAllLines(reviewPath).Any(line => line.Contains("broken.pdf")));

            var errorsPath = Path.Combine(tmpDir, "errors.log");
            ManifestWriter.WriteErrors(errorsPath, new[] { "broken.pdf: encrypted" });
            Check("errors.log пишется",
                File.Exists(errorsPath) && File.ReadAllText(errorsPath).Contains("broken.pdf"));
        }
        catch (Exception ex)
        {
            // Среда без права записи не должна валить самопроверку целиком.
            Check("selftest: временная папка (" + ex.GetType().Name + ")", false);
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }

        // Дубли: реквизиты считаются доказательством только при номере, дате и заказчике/ИНН (ревью 08.12.2026)
        DocumentItem Doc(string id, string number, string customer, string date = "07.12.2026")
        {
            var doc = new DocumentItem { DocId = id, Type = "act" };
            doc.Fields["number"] = number;
            doc.Fields["customer"] = customer;
            doc.Fields["date"] = date;
            return doc;
        }
        var d1 = Doc("D0001", "123", "ООО Альфа");
        var d2 = Doc("D0002", "123", "ООО Бета");
        var d3 = Doc("D0003", "123", "ООО Альфа");
        var d4 = Doc("D0004", "123", "ООО Альфа", "");
        DuplicateDetector.Mark(new List<DocumentItem> { d1, d2, d3, d4 });
        Check("одинаковый номер у разных заказчиков — не дубль", d2.DuplicateOf == null);
        Check("одинаковые номер, дата и заказчик — дубль", d3.DuplicateOf == "D0001");
        Check("номер и заказчик без даты — не дубль", d4.DuplicateOf == null);

        // CSV: имя файла с «;» не сдвигает колонки (ревью 08.12.2026)
        var csvDoc = new DocumentItem { DocId = "D1", Type = "act" };
        csvDoc.Fields["number"] = "1";
        var csvGroup = new DocumentGroup { Key = "k" };
        csvGroup.Docs.Add(csvDoc);
        var csvItem = new ResultItem { Group = csvGroup, FileName = "акт;1.pdf", Status = ItemStatus.Ok };
        var csvPath = Path.Combine(AppContext.BaseDirectory, "selftest-csv-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            ManifestWriter.WriteManifest(csvPath, new[] { csvItem });
            var csvLine = File.ReadAllLines(csvPath)[1];
            Check("имя с «;» экранируется кавычками", csvLine.Contains("\"акт;1.pdf\""));
        }
        catch (Exception ex)
        {
            Check("selftest: запись CSV (" + ex.GetType().Name + ")", false);
        }
        finally
        {
            try { if (File.Exists(csvPath)) File.Delete(csvPath); } catch { }
        }

        // «Пары»: страницы разных PDF не склеиваются (ревью 08.12.2026)
        PageRef PP(string src, int index) => new() { SourcePath = src, Index = index, Text = "лист" };
        var pairPages = Pipeline.SplitIntoPairs(new[]
        {
            PP(@"C:\in\a.pdf", 1), PP(@"C:\in\b.pdf", 1), PP(@"C:\in\a.pdf", 2), PP(@"C:\in\b.pdf", 2),
        });
        Check("пары не смешивают файлы", pairPages.Count == 2 &&
            pairPages.All(g => g.Select(p => p.SourcePath).Distinct().Count() == 1));

        // Отброшенная пустая страница видна в манифесте (ревью 08.12.2026)
        var accDoc = new DocumentItem { DocId = "A1", Type = "act" };
        accDoc.Pages.Add(new PageRef { SourcePath = @"C:\in\a.pdf", Index = 1, Text = "текст страницы" });
        var accGroup = new DocumentGroup { Key = "k" };
        accGroup.Docs.Add(accDoc);
        var accItem = new ResultItem { Group = accGroup, FileName = "a.pdf" };
        var accMap = new Dictionary<string, (int Pages, string? Error)>
        {
            [@"C:\in\a.pdf"] = (2, null),
        };
        Pipeline.AnnotateSkippedPages(new List<ResultItem> { accItem }, accMap);
        var accPath = Path.Combine(AppContext.BaseDirectory, "selftest-acc-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            ManifestWriter.WriteManifest(accPath, new[] { accItem });
            var accLine = File.ReadAllLines(accPath)[1];
            Check("пропущенная пустая страница видна в манифесте",
                accLine.Contains("пропущено пустых страниц: 1"));
        }
        catch (Exception ex)
        {
            Check("selftest: манифест пропущенных страниц (" + ex.GetType().Name + ")", false);
        }
        finally
        {
            try { if (File.Exists(accPath)) File.Delete(accPath); } catch { }
        }

        return (passed, failed);
    }

    /// <summary>rules.yaml рядом с exe или выше по дереву (запуск из bin/Debug).</summary>
    private static string? FindRulesFile()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && directory != null; i++)
        {
            var candidate = Path.Combine(directory.FullName, "rules.yaml");
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        return null;
    }
}
