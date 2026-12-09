using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace DocSorter.Core;

public sealed class DetectionRule
{
    public string Pattern { get; init; } = "";
    public double Weight { get; init; } = 1;
    private Regex? _regex;

    public bool Matches(string text)
    {
        _regex ??= new Regex(Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(2));
        try
        {
            return _regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

public sealed class DocTypeRule
{
    public string Title { get; init; } = "";
    public List<DetectionRule> Detect { get; init; } = new();
    public double MinScore { get; init; } = 1;
    public List<string> Number { get; init; } = new();
    public List<string> Customer { get; init; } = new();
    public List<string> Date { get; init; } = new();
}

public sealed class OcrSettings
{
    public string Language { get; init; } = "ru";
    public int RenderWidth { get; init; } = 2550;
}

public sealed class VisionSettings
{
    public string Endpoint { get; init; } = "http://127.0.0.1:11434";
    public List<string> Models { get; init; } = new();
    public int MinAgreement { get; init; } = 2;
    public List<int> Dpi { get; init; } = new() { 400, 600 };
}

public sealed class GroupingSettings
{
    public string Key { get; init; } = "inn";
    public List<string> Pairs { get; set; } = new() { "act", "invoice" };
}

public sealed class NamingSettings
{
    public Dictionary<string, string> Templates { get; init; } = new();
    public string IncompleteSuffix { get; init; } = "_неполный";
}

public sealed class OutputSettings
{
    public string Structure { get; init; } = "flat";
    public bool Copy { get; init; } = true;
}

/// <summary>Правила из rules.yaml. Правятся без пересборки программы.</summary>
public sealed class RulesConfig
{
    public string SellerInn { get; init; } = "";
    public OcrSettings Ocr { get; init; } = new();
    public Dictionary<string, DocTypeRule> Types { get; init; } = new();
    public GroupingSettings Grouping { get; init; } = new();
    public NamingSettings Naming { get; init; } = new();
    public VisionSettings Vision { get; init; } = new();
    public Dictionary<string, List<string>> Anchors { get; init; } = new();
    public OutputSettings Output { get; init; } = new();
    public string SourcePath { get; init; } = "";

    public static RulesConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Не найден файл правил: {path}", path);

        var text = File.ReadAllText(path);
        var root = new DeserializerBuilder().Build().Deserialize<Dictionary<object, object>>(text)
                   ?? throw new InvalidDataException("Пустой rules.yaml");

        var map = (IDictionary<object, object>)root;
        string Str(string key, string fallback = "") =>
            map.TryGetValue(key, out var v) && v != null ? v.ToString() ?? fallback : fallback;
        IDictionary<object, object> Dict(string key) =>
            map.TryGetValue(key, out var v) && v is IDictionary<object, object> d ? d : new Dictionary<object, object>();

        var ocrDict = Dict("ocr");
        var ocr = new OcrSettings
        {
            Language = ocrDict.TryGetValue("lang", out var lang) ? lang?.ToString() ?? "ru" : "ru",
            RenderWidth = ocrDict.TryGetValue("render_width", out var rw) && int.TryParse(rw?.ToString(), out var w)
                ? w : 2550,
        };

        var types = new Dictionary<string, DocTypeRule>();
        foreach (var (typeName, value) in Dict("types"))
        {
            if (value is not IDictionary<object, object> typeDict) continue;
            var detect = new List<DetectionRule>();
            if (typeDict.TryGetValue("detect", out var detectRaw) && detectRaw is IList<object> detectList)
            {
                foreach (var entry in detectList)
                {
                    if (entry is not IDictionary<object, object> ruleDict) continue;
                    detect.Add(new DetectionRule
                    {
                        Pattern = ruleDict.TryGetValue("re", out var re) ? re?.ToString() ?? "" : "",
                        Weight = ruleDict.TryGetValue("w", out var w2) && double.TryParse(w2?.ToString(),
                            System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture,
                            out var weight) ? weight : 1,
                    });
                }
            }

            types[typeName.ToString() ?? ""] = new DocTypeRule
            {
                Title = typeDict.TryGetValue("title", out var t) ? t?.ToString() ?? typeName.ToString() ?? "" : "",
                Detect = detect,
                MinScore = typeDict.TryGetValue("min_score", out var ms) && double.TryParse(ms?.ToString(),
                    System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture,
                    out var minScore) ? minScore : 1,
                Number = Strings(typeDict, "number"),
                Customer = Strings(typeDict, "customer"),
                Date = Strings(typeDict, "date"),
            };
        }

        var groupingDict = Dict("grouping");
        var grouping = new GroupingSettings
        {
            Key = groupingDict.TryGetValue("key", out var gk) ? gk?.ToString() ?? "inn" : "inn",
            Pairs = Strings(groupingDict, "pairs"),
        };
        if (grouping.Pairs.Count == 0) grouping.Pairs = new List<string> { "act", "invoice" };

        var namingDict = Dict("naming");
        var templates = new Dictionary<string, string>();
        if (namingDict.TryGetValue("templates", out var tRaw) && tRaw is IDictionary<object, object> tMap)
        {
            foreach (var (k, v) in tMap) templates[k.ToString() ?? ""] = v?.ToString() ?? "";
        }

        var outputDict = Dict("output");
        var output = new OutputSettings
        {
            Structure = outputDict.TryGetValue("structure", out var st) ? st?.ToString() ?? "flat" : "flat",
            Copy = !outputDict.TryGetValue("copy", out var cp) || cp?.ToString()?.ToLowerInvariant() != "false",
        };

        if (types.Count == 0) throw new InvalidDataException("В rules.yaml нет типов документов (types)");

        var visionDict = Dict("vision");
        var vision = new VisionSettings
        {
            Endpoint = visionDict.TryGetValue("endpoint", out var endpoint)
                ? endpoint?.ToString() ?? "http://127.0.0.1:11434"
                : "http://127.0.0.1:11434",
            Models = Strings(visionDict, "models"),
            MinAgreement = visionDict.TryGetValue("min_agreement", out var agree) &&
                           int.TryParse(agree?.ToString(), out var agreement) ? agreement : 2,
            Dpi = Ints(visionDict, "dpi", new List<int> { 400, 600 }),
        };

        var anchors = new Dictionary<string, List<string>>();
        foreach (var (typeName, value) in Dict("anchors"))
        {
            var list = new List<string>();
            if (value is IList<object> items)
                foreach (var item in items) list.Add(item?.ToString() ?? "");
            anchors[typeName.ToString() ?? ""] = list;
        }

        return new RulesConfig
        {
            SellerInn = Str("seller_inn"),
            Ocr = ocr,
            Types = types,
            Grouping = grouping,
            Naming = new NamingSettings
            {
                Templates = templates,
                IncompleteSuffix = namingDict.TryGetValue("incomplete_suffix", out var suf)
                    ? suf?.ToString() ?? "_неполный" : "_неполный",
            },
            Output = output,
            Vision = vision,
            Anchors = anchors,
            SourcePath = path,
        };
    }

    private static List<string> Strings(IDictionary<object, object> map, string key) =>
        map.TryGetValue(key, out var value) && value is IList<object> list
            ? list.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList()
            : new List<string>();

    private static List<int> Ints(IDictionary<object, object> map, string key, List<int> fallback) =>
        map.TryGetValue(key, out var value) && value is IList<object> list
            ? list.Select(x => int.TryParse(x?.ToString(), out var number) ? number : 0)
                  .Where(number => number > 0).ToList() is { Count: > 0 } parsed ? parsed : fallback
            : fallback;
}
