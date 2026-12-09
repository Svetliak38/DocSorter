using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using DocSorter.Core;
using DocSorter.App.RegistryReview;
using Microsoft.Win32;

using DocSorter.Core.RegistryReview;

namespace DocSorter.App;

public partial class MainWindow : Window
{
    private const string ReleaseApi = "https://api.github.com/repos/Svetliak38/DocSorter/releases/latest";
    private const string ReleasesPage = "https://github.com/Svetliak38/DocSorter/releases/latest";

    private static readonly string AppVersion =
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    private readonly ObservableCollection<ResultRow> _rows = new();
    private readonly ICollectionView _resultsView;
    private CancellationTokenSource? _cancellation;
    private PipelineResult? _result;
    private readonly string _dataDirectory;
    private readonly string _settingsPath;
    private readonly string _logPath;
    private bool _ready;
    private bool _applying;

    public MainWindow()
    {
        InitializeComponent();
        _resultsView = CollectionViewSource.GetDefaultView(_rows);
        ResultsGrid.ItemsSource = _resultsView;

        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localAppData))
            localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
        _dataDirectory = Path.Combine(localAppData, "DocSorter");
        _settingsPath = Path.Combine(_dataDirectory, "settings.json");
        _logPath = Path.Combine(_dataDirectory, "DocSorter.log");

        MigrateLegacyFile(Path.Combine(AppContext.BaseDirectory, "DocSorter.log"), _logPath);
        MigrateLegacyFile(Path.Combine(AppContext.BaseDirectory, "settings.json"), _settingsPath);
        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(roamingAppData))
            MigrateLegacyFile(Path.Combine(roamingAppData, "DocSorter", "settings.json"), _settingsPath);
        LoadSettings();
        ApplySkin(SkinCodes[Math.Clamp(ThemeBox.SelectedIndex, 0, SkinCodes.Length - 1)]);
        WriteLog($"startup: theme index={ThemeBox.SelectedIndex}, item={(ThemeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content}, lang={Localization.LanguageCode}");
        Localization.Current = (Localization.UiLanguage)LangBox.SelectedIndex;
        ApplyLocalization();
        _ready = true;
        UpdateComboTexts();
        if (!File.Exists(_settingsPath)) SaveSettings();
        Loaded += (_, _) =>
        {
            ApplyLocalization();
            ApplySkin(SkinCodes[Math.Clamp(ThemeBox.SelectedIndex, 0, SkinCodes.Length - 1)]);

            var shotArgs = Environment.GetCommandLineArgs();
            var shotIndex = Array.IndexOf(shotArgs, "--screenshot");
            if (shotIndex >= 0)
            {
                var target = shotIndex + 1 < shotArgs.Length
                    ? shotArgs[shotIndex + 1]
                    : Path.Combine(AppContext.BaseDirectory, "screenshot.png");
                Dispatcher.BeginInvoke(new Action(() => CaptureWindow(target)),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }

        WriteLog($"startup: theme index={ThemeBox.SelectedIndex}, item={(ThemeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content}, lang={Localization.LanguageCode}");

            if (Environment.GetCommandLineArgs().Contains("--smoke"))
            {
                ModeBox.SelectedIndex = 2;
                ThemeBox.SelectedIndex = 3;
                Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                var mode = (ModeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content;
                WriteLog($"smoke lang={Localization.LanguageCode}; title={Title}; run={RunButton.Content}; clear={ClearButton.Content}; mode={mode}; status={StatusText.Text}; skin={ThemeBox.SelectedIndex}; langSel={((System.Windows.Controls.ComboBoxItem)LangBox.SelectedItem)?.Content}; langItems={string.Join(",", LangBox.Items.OfType<System.Windows.Controls.ComboBoxItem>().Select(i => i.Content))}; themeSel={((System.Windows.Controls.ComboBoxItem)ThemeBox.SelectedItem)?.Content}; drawn={(ThemeBox.Template.FindName("SelectedText", ThemeBox) as System.Windows.Controls.TextBlock)?.Text}; themeIdx={ThemeBox.SelectedIndex}");
            }
        };
    }

    private void CaptureWindow(string path)
    {
        try
        {
            var width = (int)Math.Max(1, ActualWidth);
            var height = (int)Math.Max(1, ActualHeight);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(this);

            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }
        catch (Exception exception)
        {
            WriteLog($"screenshot failed: {exception.Message}");
        }
        finally
        {
            Close();
        }
    }

    private void UpdateTitle()
    {
        Title = $"DocSorter {AppVersion} beta — {Localization.T("сортировка документов")}";
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        StatusText.Text = "Проверяю обновления…";

        try
        {
            using var http = new System.Net.Http.HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DocSorter");
            http.Timeout = TimeSpan.FromSeconds(20);

            var json = await http.GetStringAsync(ReleaseApi);
            using var document = System.Text.Json.JsonDocument.Parse(json);

            var tag = (document.RootElement.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');
            var page = document.RootElement.TryGetProperty("html_url", out var html)
                ? html.GetString() ?? ReleasesPage
                : ReleasesPage;

            if (Version.TryParse(tag, out var latest) && latest > new Version(AppVersion))
            {
                var answer = MessageBox.Show(this,
                    $"Доступна новая версия: {tag}.\nУстановлена: {AppVersion}.\n\nОткрыть страницу загрузки?",
                    "DocSorter", MessageBoxButton.YesNo, MessageBoxImage.Information);

                if (answer == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
            }
            else
            {
                MessageBox.Show(this,
                    $"Установлена последняя версия: {AppVersion} beta.",
                    "DocSorter", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception exception)
        {
            WriteLog($"update check failed: {exception.Message}");
            MessageBox.Show(this,
                $"Не удалось проверить обновления.\n\n{exception.Message}\n\n" +
                "Проверьте интернет или откройте страницу релизов вручную.",
                "DocSorter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            UpdateButton.IsEnabled = true;
            StatusText.Text = Localization.T("Готов к работе");
        }
    }

    private void Mode_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_ready && !_applying) return;
        UpdateComboTexts();
    }

    /// <summary>Прописывает в закрытые поля ComboBox текст выбранного пункта.</summary>
    private void UpdateComboTexts()
    {
        foreach (var combo in new[] { ThemeBox, LangBox, ModeBox })
        {
            var text = (combo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content as string ?? "";
            if (combo.Template.FindName("SelectedText", combo) is System.Windows.Controls.TextBlock block)
                block.Text = text;
        }
    }

    /// <summary>Перерисовывает закрытое поле ComboBox, не меняя выбор.</summary>
    private void RefreshCombo(System.Windows.Controls.ComboBox combo)
    {
        var index = combo.SelectedIndex;
        if (index < 0) return;

        _applying = true;
        try
        {
            combo.SelectedIndex = -1;
            combo.SelectedIndex = index;
            combo.InvalidateVisual();
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>Переводит интерфейс, не сбивая выбранные пункты списков.</summary>
    private void ApplyLocalization()
    {
        var theme = ThemeBox.SelectedIndex;
        var language = LangBox.SelectedIndex;
        var mode = ModeBox.SelectedIndex;

        _applying = true;
        try
        {
            Localization.Apply(this);
        }
        finally
        {
            ThemeBox.SelectedIndex = theme;
            LangBox.SelectedIndex = language;
            ModeBox.SelectedIndex = mode;
            _applying = false;

            UpdateComboTexts();
            UpdateTitle();
            UpdateResultCounts();
        }
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return;

            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsPath));
            if (settings == null) return;

            InputBox.Text = settings.Input ?? "";
            OutputBox.Text = settings.Output ?? "";
            SplitBox.IsChecked = settings.Split;
            CouBox.Text = settings.Cou ?? "";
            ThemeBox.SelectedIndex = Array.IndexOf(SkinCodes, settings.Theme) is var skin && skin >= 0
                ? skin
                : settings.Theme == "dark" ? 0 : 1;
            LangBox.SelectedIndex = settings.Lang switch { "en" => 1, "zh" => 2, _ => 0 };
        }
        catch (Exception)
        {
            // настройки не критичны
        }
    }

    private void SaveSettings()
    {
        if (_applying) return;
        var json = JsonSerializer.Serialize(new Settings
        {
            Input = InputBox.Text,
            Output = OutputBox.Text,
            Split = SplitBox.IsChecked == true,
            Cou = CouBox.Text,
            Theme = SkinCodes[Math.Clamp(ThemeBox.SelectedIndex, 0, SkinCodes.Length - 1)],
            Lang = Localization.LanguageCode,
        }, new JsonSerializerOptions { WriteIndented = true });

        try
        {
            Directory.CreateDirectory(_dataDirectory);
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception exception)
        {
            WriteLog($"settings save failed: {exception.Message}");
        }
    }

    private void MigrateLegacyFile(string source, string destination)
    {
        if (File.Exists(destination) || !File.Exists(source)) return;

        try
        {
            Directory.CreateDirectory(_dataDirectory);
            File.Copy(source, destination, overwrite: false);
        }
        catch (IOException)
        {
            // Старый файл остаётся на месте, даже если его не удалось прочитать.
        }
        catch (UnauthorizedAccessException)
        {
            // Программа может работать без сохранения настроек и журнала.
        }
    }


    private void PickInput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Папка со сканами" };
        if (dialog.ShowDialog() != true) return;
        InputBox.Text = dialog.FolderName;
        SaveSettings();
    }

    private void Lang_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_ready || _applying || LangBox.SelectedIndex < 0) return;
        Localization.Current = (Localization.UiLanguage)LangBox.SelectedIndex;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyLocalization();
            WriteLog($"language -> {Localization.LanguageCode}");
            SaveSettings();
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Theme_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_ready || _applying) return;
        var index = Math.Clamp(ThemeBox.SelectedIndex, 0, SkinCodes.Length - 1);
        var code = SkinCodes[index];
        WriteLog($"theme changed: index={index}, code={code}, item={(ThemeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content}");

        Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplySkin(code);
            UpdateComboTexts();
            WriteLog($"theme applied: code={code}, index_now={ThemeBox.SelectedIndex}, item_now={(ThemeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content}");
            SaveSettings();
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private static readonly string[] SkinCodes = { "graphite", "classic", "minimal", "comfort" };

    private static readonly Dictionary<string, Dictionary<string, string>> Skins = new()
    {
        ["graphite"] = new()
        {
            ["WindowBg"] = "#1E1E1E", ["WindowFg"] = "#EEEEEE", ["MutedFg"] = "#B8B8B8",
            ["InputBg"] = "#2D2D30", ["InputFg"] = "#EEEEEE", ["GridBg"] = "#252526",
            ["GridAlt"] = "#2D2D30", ["GridFg"] = "#EEEEEE", ["PanelBg"] = "#2D2D30",
            ["Line"] = "#555555", ["HoverBg"] = "#3A5A7A",
            ["Accent"] = "#4FC3F7", ["AccentFg"] = "#102027",
        },
        ["classic"] = new()
        {
            ["WindowBg"] = "#F0F2F5", ["WindowFg"] = "#333333", ["MutedFg"] = "#666666",
            ["InputBg"] = "#FFFFFF", ["InputFg"] = "#333333", ["GridBg"] = "#FFFFFF",
            ["GridAlt"] = "#F9F9F9", ["GridFg"] = "#333333", ["PanelBg"] = "#FFFFFF",
            ["Line"] = "#D3D3D3", ["HoverBg"] = "#E0F2FF",
            ["Accent"] = "#2D8FD5", ["AccentFg"] = "#FFFFFF",
        },
        ["minimal"] = new()
        {
            ["WindowBg"] = "#282C34", ["WindowFg"] = "#ABB2BF", ["MutedFg"] = "#989DAB",
            ["InputBg"] = "#373E4A", ["InputFg"] = "#E6E9EF", ["GridBg"] = "#282C34",
            ["GridAlt"] = "#3E4451", ["GridFg"] = "#ABB2BF", ["PanelBg"] = "#373E4A",
            ["Line"] = "#2E3440", ["HoverBg"] = "#313640",
            ["Accent"] = "#4FC3F7", ["AccentFg"] = "#102027",
        },
        ["comfort"] = new()
        {
            ["WindowBg"] = "#E6E6FA", ["WindowFg"] = "#4A4A4A", ["MutedFg"] = "#777777",
            ["InputBg"] = "#F8F8FF", ["InputFg"] = "#4A4A4A", ["GridBg"] = "#F8F8FF",
            ["GridAlt"] = "#F0F0F8", ["GridFg"] = "#4A4A4A", ["PanelBg"] = "#F8F8FF",
            ["Line"] = "#D1D1D1", ["HoverBg"] = "#F0E6F3",
            ["Accent"] = "#9E5D98", ["AccentFg"] = "#FFFFFF",
        },
    };

    private void ApplyTheme(bool dark)
    {
        ApplySkin(dark ? "graphite" : "classic");
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void ApplySkin(string code)
    {
        if (!Skins.TryGetValue(code, out var palette)) palette = Skins["graphite"];

        var converter = new System.Windows.Media.BrushConverter();
        foreach (var (key, color) in palette)
        {
            Application.Current.Resources[key] =
                converter.ConvertFromString(color) as System.Windows.Media.Brush;
        }

        ApplyTitleBar(code is "graphite" or "minimal");
    }

    private void ApplyTitleBar(bool dark)
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            var value = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)); // тёмный заголовок
        }
        catch (Exception)
        {
            // на старых сборках Windows атрибута нет — не критично
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in FindAll<T>(child)) yield return nested;
        }
    }

    private void PickCou_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Файл реестр (Excel или CSV)",
            Filter = "Таблицы (*.xlsx;*.xlsm;*.csv)|*.xlsx;*.xlsm;*.csv|Все файлы (*.*)|*.*",
        };
        if (dialog.ShowDialog() == true) CouBox.Text = dialog.FileName;
    }

    private void PickOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Куда складывать результат" };
        if (dialog.ShowDialog() != true) return;

        var writable = Pipeline.TryPrepareOutput(dialog.FolderName, out var accessError);
        if (!writable)
        {
            var answer = MessageBox.Show(this,
                $"В папку «{dialog.FolderName}» запись не удалась.\n\n" +
                $"Причина: {accessError}\n\n" +
                "Всё равно использовать эту папку? Если запись не пойдёт, " +
                "результат сохранится рядом с программой.",
                "DocSorter", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes) return;
        }

        OutputBox.Text = dialog.FolderName;
        SaveSettings();
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        var input = InputBox.Text.Trim();
        if (input.Length == 0 || !Directory.Exists(input))
        {
            MessageBox.Show(this, "Выберите папку со сканами", "DocSorter",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var requested = OutputBox.Text.Trim();
        if (requested.Length == 0) requested = Path.Combine(AppContext.BaseDirectory, "Результат");

        var output = ResolveWritableOutput(requested);
        if (output == null) return;
        if (!string.Equals(output, requested, StringComparison.OrdinalIgnoreCase))
        {
            OutputBox.Text = output;
            Log($"Папка «{requested}» недоступна для записи — результат будет в «{output}»");
        }

        SaveSettings();
        ResetResults();
        LogBox.Clear();
        _result = null;
        OpenFolderButton.IsEnabled = false;
        OpenRegistryButton.IsEnabled = false;
        FillRegistryButton.IsEnabled = false;
        OpenReviewButton.IsEnabled = false;
        RunButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        Progress.Value = 0;

        _cancellation = new CancellationTokenSource();
        var progress = new Progress<PipelineProgress>(OnProgress);

        try
        {
            var pipeline = new Pipeline();
            var result = await pipeline.RunAsync(
                new PipelineOptions(input, output, SplitBox.IsChecked == true,
                    Mode: ModeBox.SelectedIndex switch
                    {
                        1 => OutputMode.Single,
                        2 => OutputMode.Pairs,
                        3 => OutputMode.ByCou,
                        4 => OutputMode.SortByType,
                        _ => OutputMode.Sets,
                    },
                    CouPath: CouBox.Text.Trim().Length > 0 ? CouBox.Text.Trim() : null),
                progress, _cancellation.Token);

            _result = result;
            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = Localization.T("Остановлено");
            Log("Остановлено пользователем");
        }
        catch (Exception exception)
        {
            StatusText.Text = Localization.T("Ошибка");
            Log("Ошибка: " + exception.Message);
            MessageBox.Show(this, exception.Message, "DocSorter", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RunButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    /// <summary>Ищет первую папку, в которую реально можно писать.</summary>
    /// <summary>Использует выбранную папку; если писать нельзя — спрашивает про запасную.</summary>
    private string? ResolveWritableOutput(string preferred)
    {
        if (Pipeline.TryPrepareOutput(preferred, out _)) return preferred;

        var fallbacks = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Результат"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DocSorter", "Результат"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSorter", "Результат"),
        };

        var fallback = fallbacks
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(candidate => Pipeline.TryPrepareOutput(candidate, out _));

        if (fallback == null)
        {
            MessageBox.Show(this,
                "Ни в одну папку не удалось записать результат.\n\n" +
                "Выберите в поле «Куда» обычную папку, например D:\\Документы.",
                "DocSorter", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }

        MessageBox.Show(this,
            $"В папку «{preferred}» записать не удалось (нет прав).\n\n" +
            $"Результат будет сохранён в «{fallback}».",
            "DocSorter", MessageBoxButton.OK, MessageBoxImage.Information);
        return fallback;
    }

    private void OnProgress(PipelineProgress progress)
    {
        if (progress.Total > 0)
        {
            Progress.Maximum = progress.Total;
            Progress.Value = progress.Done;
        }

        StatusText.Text = $"{progress.Message} ({progress.Done}/{progress.Total})";
        if (progress.Stage is "render" or "ocr")
            Log(progress.Message);
    }

    private void ShowResult(PipelineResult result)
    {
        foreach (var item in result.Items)
        {
            // У строки может не быть документа: битый/пустой PDF остаётся в отчётах.
            var document = item.Docs.FirstOrDefault();
            _rows.Add(new ResultRow
            {
                FileName = item.FileName,
                Type = document == null
                    ? ""
                    : document.Field("title").Length > 0 ? document.Field("title") : document.Type,
                Customer = document?.Field("customer") ?? "",
                Number = document?.Field("number") ?? "",
                Date = document?.Field("date") ?? "",
                ItemStatus = item.Status,
                Status = Localization.T(StatusLabel(item.Status)),
                Note = item.Note,
            });
        }
        UpdateResultCounts();

        var elapsed = TimeSpan.FromSeconds(result.ElapsedSeconds);
        var savedMinutes = result.Items.Count * 3; // грубая оценка: 3 минуты ручной работы на документ

        StatusText.Text =
            $"Готово за {FormatTime(elapsed)} · " +
            $"сэкономлено ≈ {FormatTime(TimeSpan.FromMinutes(savedMinutes))}";

        Log($"Файлов: {result.FilesTotal}, страниц: {result.PagesTotal}, документов: {result.Items.Count}");
        foreach (var error in result.Errors) Log("Ошибка: " + error);

        OpenFolderButton.IsEnabled = Directory.Exists(result.OutputDir);
        OpenRegistryButton.IsEnabled = result.RegistryPath != null && File.Exists(result.RegistryPath);
        FillRegistryButton.IsEnabled = RegistryBatch.From(result).Documents.Length > 0;
        OpenReviewButton.IsEnabled = result.ReviewPath != null && File.Exists(result.ReviewPath);
        Progress.Value = Progress.Maximum;
    }

    private static string FormatTime(TimeSpan value)
    {
        if (value.TotalHours >= 1) return $"{(int)value.TotalHours} ч {value.Minutes} мин";
        if (value.TotalMinutes >= 1) return $"{value.Minutes} мин {value.Seconds} с";
        return $"{value.Seconds} с";
    }

    private void UpdateResultCounts()
    {
        var reviewCount = _rows.Count(row => row.RequiresReview);
        ResultCountsText.Text = string.Format(Localization.T("Всего {0} · На проверку {1}"),
            _rows.Count, reviewCount);
        ReviewOnlyBox.IsEnabled = reviewCount > 0;
    }

    private void ReviewFilter_Changed(object sender, RoutedEventArgs e)
    {
        _resultsView.Filter = ReviewOnlyBox.IsChecked == true
            ? item => item is ResultRow { RequiresReview: true }
            : null;
    }

    private void ResetResults()
    {
        _rows.Clear();
        ReviewOnlyBox.IsChecked = false;
        UpdateResultCounts();
    }

    private static string StatusLabel(ItemStatus status) => status switch
    {
        ItemStatus.Ok => "готово",
        ItemStatus.Review => "проверить",
        ItemStatus.Incomplete => "неполный",
        ItemStatus.Duplicate => "дубль",
        _ => "ошибка",
    };

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        StatusText.Text = Localization.T("Останавливаю…");
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        LogBox.Clear();
        ResetResults();
        _result = null;
        OpenFolderButton.IsEnabled = false;
        OpenRegistryButton.IsEnabled = false;
        FillRegistryButton.IsEnabled = false;
        OpenReviewButton.IsEnabled = false;
        Progress.Value = 0;
        StatusText.Text = Localization.T("Готов к работе");
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _result?.OutputDir;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) folder = OutputBox.Text;

        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            MessageBox.Show(this, "Папка результата не найдена.", "DocSorter",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        OpenWithShell(folder);
    }

    /// <summary>Открывает папку или файл через проводник; ошибки показывает, а не глотает.</summary>
    private void OpenWithShell(string path, bool createDirectory = false)
    {
        try
        {
            if (createDirectory) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            WriteLog($"open failed: {path}: {exception.Message}");
            MessageBox.Show(this,
                $"Не удалось открыть:\n{path}\n\n{exception.Message}",
                "DocSorter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) =>
        OpenWithShell(_dataDirectory, createDirectory: true);

    private void WriteLog(string message)
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            File.AppendAllText(_logPath,
                $"{DateTime.Now:dd.MM.yyyy HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch
        {
            // журнал не критичен
        }
    }

    private void OpenReview_Click(object sender, RoutedEventArgs e)
    {
        if (_result?.ReviewPath is { } path && File.Exists(path)) OpenWithShell(path);
    }

    private void FillRegistry_Click(object sender, RoutedEventArgs e)
    {
        if (_result is null)
            return;
        var batch = RegistryBatch.From(_result);
        if (batch.Documents.Length == 0)
            return;
        new RegistryReviewWindow(batch, CouBox.Text.Trim()) { Owner = this }.ShowDialog();
    }

    private void OpenRegistry_Click(object sender, RoutedEventArgs e)
    {
        if (_result?.RegistryPath is { } path && File.Exists(path)) OpenWithShell(path);
    }

    private void Log(string message)
    {
        LogBox.AppendText(message + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private sealed class Settings
    {
        public string? Input { get; set; }
        public string? Output { get; set; }
        public bool Split { get; set; }
        public string? Cou { get; set; }
        public string? Theme { get; set; }
        public string? Lang { get; set; }
    }
}

public sealed class ResultRow
{
    public string FileName { get; init; } = "";
    public string Type { get; init; } = "";
    public string Customer { get; init; } = "";
    public string Number { get; init; } = "";
    public string Date { get; init; } = "";
    public string Status { get; init; } = "";
    public ItemStatus ItemStatus { get; init; }
    public bool RequiresReview => ItemStatus is ItemStatus.Review or ItemStatus.Incomplete or ItemStatus.Error;
    public string Note { get; init; } = "";
}
