using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DocSorter.App;

/// <summary>Перевод интерфейса: русский, английский, китайский (упрощённый).</summary>
public static class Localization
{
    public enum UiLanguage
    {
        Russian = 0,
        English = 1,
        Chinese = 2,
    }

    public static UiLanguage Current { get; set; } = UiLanguage.Russian;

    private static readonly Dictionary<string, (string En, string Zh)> Map = new()
    {
        ["DocSorter — сортировка документов"] = ("DocSorter — document sorting", "DocSorter — 文档分拣"),
        ["Папки"] = ("Folders", "文件夹"),
        ["Откуда:"] = ("From:", "来源："),
        ["Куда:"] = ("To:", "目标："),
        ["Реестр:"] = ("Registry:", "登记表："),
        ["Выбрать…"] = ("Browse…", "浏览…"),
        ["Разобрать"] = ("Process", "开始处理"),
        ["Остановить"] = ("Stop", "停止"),
        ["Режим:"] = ("Mode:", "模式："),
        ["Комплекты: акт + счёт-фактура по заказчикам"] = ("Sets: act + invoice per customer", "套件：按客户合并验收单和发票"),
        ["Один PDF: склеить все страницы подряд"] = ("Single PDF: merge all pages", "单个 PDF：按顺序合并所有页面"),
        ["Пары: основной лист + оборот (2 стр.)"] = ("Pairs: main sheet + reverse (2 pages)", "成对：主页 + 背面（2 页）"),
        ["По реестру: папки по собственникам контейнеров"] = ("By registry: folders by container owner", "按登记表：按集装箱所有者分文件夹"),
        ["Сортировка по типам: разложить по папкам"] = ("Sort by type: split into folders", "按类型排序：分文件夹"),
        ["Делить блоки"] = ("Split blocks", "拆分批次"),
        ["Тема:"] = ("Theme:", "主题："),
        ["Светлая"] = ("Light", "浅色"),
        ["Тёмная"] = ("Dark", "深色"),
        ["Русский"] = ("Russian", "俄语"),
        ["Английский"] = ("English", "英语"),
        ["Китайский"] = ("Chinese", "中文"),
        ["Графит"] = ("Graphite", "石墨"),
        ["Классика"] = ("Classic", "经典"),
        ["Минимализм"] = ("Minimal", "极简"),
        ["Комфорт"] = ("Comfort", "舒适"),
        ["Язык:"] = ("Language:", "语言："),
        ["Готов к работе"] = ("Ready", "就绪"),
        ["Результаты"] = ("Results", "结果"),
        ["Всего {0} · На проверку {1}"] = ("Total {0} · To review {1}", "共 {0} 项 · 待检查 {1} 项"),
        ["Только на проверку"] = ("Review only", "仅显示待检查项"),
        ["Файл"] = ("File", "文件"),
        ["Тип"] = ("Type", "类型"),
        ["Заказчик"] = ("Customer", "客户"),
        ["Номер"] = ("Number", "编号"),
        ["Дата"] = ("Date", "日期"),
        ["Статус"] = ("Status", "状态"),
        ["Комментарий"] = ("Comment", "备注"),
        ["Очистить"] = ("Clear", "清除"),
        ["Проверить обновления"] = ("Check for updates", "检查更新"),
        ["сортировка документов"] = ("document sorting", "文档分拣"),
        ["Открыть папку данных"] = ("Open data folder", "打开数据文件夹"),
        ["Открыть папку"] = ("Open folder", "打开文件夹"),
        ["Открыть реестр"] = ("Open registry", "打开登记表"),
        ["Заполнить реестр"] = ("Fill registry", "填写登记表"),
        ["Открыть review.csv"] = ("Open review.csv", "打开 review.csv"),
        ["готово"] = ("done", "完成"),
        ["проверить"] = ("review", "检查"),
        ["неполные"] = ("incomplete", "不完整"),
        ["неполный"] = ("incomplete set", "套件不完整"),
        ["дубль"] = ("duplicate file", "重复文件"),
        ["ошибка"] = ("error", "错误"),
        ["дубликат"] = ("duplicate", "重复"),
    };

    public static string T(string text)
    {
        var russian = Resolve(text);
        if (russian == null) return text;
        if (Current == UiLanguage.Russian) return russian;
        var pair = Map[russian];
        return Current == UiLanguage.English ? pair.En : pair.Zh;
    }

    /// <summary>Находит русский оригинал по тексту на любом из трёх языков.</summary>
    private static string? Resolve(string text)
    {
        if (Map.ContainsKey(text)) return text;
        foreach (var (russian, pair) in Map)
        {
            if (pair.En == text || pair.Zh == text) return russian;
        }

        return null;
    }

    public static string LanguageCode => Current switch
    {
        UiLanguage.English => "en",
        UiLanguage.Chinese => "zh",
        _ => "ru",
    };

    /// <summary>Переводит все подписи окна по их текущему русскому тексту.</summary>
    public static void Apply(Window window)
    {
        window.Title = T(window.Title);
        Walk(window);
        WalkLogical(window);

        // пункты выпадающих списков живут в Items, а не в визуальном дереве
        foreach (var combo in FindAll<ComboBox>(window))
        {
            foreach (var item in combo.Items)
            {
                if (item is ComboBoxItem { Content: string content })
                    ((ComboBoxItem)item).Content = T(content);
            }
        }

        if (window.FindName("ResultsGrid") is DataGrid grid)
        {
            foreach (var column in grid.Columns)
            {
                if (column.Header is string header) column.Header = T(header);
            }
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in FindAll<T>(child)) yield return nested;
        }
    }

    private static void WalkLogical(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dependency) continue;

            switch (dependency)
            {
                case TextBlock text:
                    text.Text = T(text.Text);
                    break;
                case HeaderedContentControl headered when headered.Header is string header:
                    headered.Header = T(header);
                    break;
                case ContentControl control when control.Content is string content:
                    control.Content = T(content);
                    break;
            }

            WalkLogical(dependency);
        }
    }

    private static void Walk(DependencyObject root)
    {
        var children = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < children; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            switch (child)
            {
                case TextBlock text:
                    text.Text = T(text.Text);
                    break;
                case HeaderedContentControl headered when headered.Header is string header:
                    headered.Header = T(header);
                    break;
                case ContentControl control when control.Content is string content:
                    control.Content = T(content);
                    break;
            }

            Walk(child);
        }
    }
}
