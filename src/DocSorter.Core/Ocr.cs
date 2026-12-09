using System.Globalization;
using System.Text;
using Docnet.Core;
using Docnet.Core.Models;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Globalization;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace DocSorter.Core;

/// <summary>Рендер PDF через PDFium и распознавание через Windows OCR (офлайн).</summary>
public sealed class OcrService
{
    private static readonly int[] Angles = { 0, 90, 180, 270 };
    private static readonly string[] Keywords =
    {
        "оригинал", "накладная", "отправка", "станция", "получатель", "отправитель",
        "вагон", "акт", "счёт-фактура", "счет-фактура", "заказчик", "покупатель", "инн",
    };

    private readonly OcrEngine? _engine;
    private readonly OcrEngine? _containerEngine;
    private readonly InvalidOperationException? _engineError;
    private readonly List<OcrEngine> _extraEngines = new();
    private readonly int _renderWidth;
    private readonly string _cacheDir;

    /// <summary>Столько символов текстового слоя достаточно, чтобы не гонять OCR.</summary>
    private const int TextLayerMinChars = 40;

    public OcrService(OcrSettings settings, string cacheDir)
    {
        _renderWidth = settings.RenderWidth > 0 ? settings.RenderWidth : 3600;
        _cacheDir = cacheDir;
        Directory.CreateDirectory(_cacheDir);

        // OCR может отсутствовать (нет языкового пакета) — это не мешает PDF с текстовым слоем.
        try
        {
            var language = new Language(settings.Language);
            _engine = OcrEngine.TryCreateFromLanguage(language)
                      ?? throw new InvalidOperationException(
                          $"Windows OCR для языка '{settings.Language}' недоступен. Установите языковой пакет.");
        }
        catch (Exception exception)
        {
            _engine = null;
            _engineError = new InvalidOperationException(
                $"Windows OCR для языка '{settings.Language}' недоступен. Установите языковой пакет.",
                exception);
        }

        foreach (var tag in new[] { "en-US", "zh-Hans" })
        {
            try
            {
                var extraLanguage = new Language(tag);
                if (!OcrEngine.IsLanguageSupported(extraLanguage)) continue;

                var extra = _engine?.RecognizerLanguage.LanguageTag == tag
                    ? _engine
                    : OcrEngine.TryCreateFromLanguage(extraLanguage);
                if (tag == "en-US") _containerEngine = extra;
                if (_engine != null && extra != null && extra != _engine)
                    _extraEngines.Add(extra);
            }
            catch (Exception)
            {
                // языка нет — работаем без него
            }
        }
    }

    public Task<List<PageRef>> ProcessPdfAsync(
        string pdfPath,
        string tempDir,
        IProgress<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Process(pdfPath, tempDir, log, cancellationToken), cancellationToken);
    }

    private List<PageRef> Process(
        string pdfPath,
        string tempDir,
        IProgress<string>? log,
        CancellationToken cancellationToken)
    {
        var pages = new List<PageRef>();
        var fileHash = HashFile(pdfPath)[..20];
        var (width, height) = PageSize(pdfPath, _renderWidth);

        // Docnet требует первый размер не больше второго. У повёрнутой страницы
        // пропорции приходят «наоборот» — иначе весь файл падал с ArgumentException.
        PageDimensions dimensions;
        try
        {
            dimensions = new PageDimensions(width, height);
        }
        catch (ArgumentException)
        {
            dimensions = new PageDimensions(Math.Min(width, height), Math.Max(width, height));
        }

        using var reader = DocLib.Instance.GetDocReader(pdfPath, dimensions);
        var pageCount = reader.GetPageCount();

        for (var index = 0; index < pageCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageNumber = index + 1;
            var pageRef = new PageRef { SourcePath = pdfPath, Index = pageNumber };
            using var pageReader = reader.GetPageReader(index);

            // Текстовый слой: если он есть, OCR не нужен — текст берём как есть,
            // без потери точности и без зависимости от языкового пакета.
            var hasTextLayer = false;
            try
            {
                var embedded = pageReader.GetText();
                if (!string.IsNullOrWhiteSpace(embedded) && embedded.Trim().Length >= TextLayerMinChars)
                {
                    // Неразрывные пробелы из PDF ломают регулярки — приводим к обычным.
                    pageRef.Text = embedded.Replace('\u00A0', ' ').Replace('\u00AD', '-').Trim();
                    pageRef.HasTextLayer = true;
                    hasTextLayer = true;
                }
            }
            catch (Exception)
            {
                // текстового слоя нет — обычный путь через OCR
            }

            var raw = pageReader.GetImage();
            var actualWidth = pageReader.GetPageWidth();
            var actualHeight = pageReader.GetPageHeight();
            var cachePath = Path.Combine(_cacheDir, $"{fileHash}_{actualWidth}x{actualHeight}_p{pageNumber}.txt");
            var cacheHadWords = false;

            try
            {
                if (File.Exists(cachePath))
                {
                    var cached = File.ReadAllText(cachePath, Encoding.UTF8);
                    var split = cached.IndexOf('\n');
                    if (split > 0 && int.TryParse(cached[..split].Replace("ANGLE=", ""), out var angle))
                    {
                        pageRef.Angle = angle;
                        var body = cached[(split + 1)..];
                        var marker = body.IndexOf("\n---\n", StringComparison.Ordinal);
                        cacheHadWords = marker >= 0;
                        if (marker < 0)
                        {
                            // старый кэш без слов — текст есть, слов нет: досчитаем OCR
                            pageRef.Text = body;
                        }
                        else
                        {
                            foreach (var line in body[..marker].Split('\n'))
                            {
                                var parts = line.Split('\t');
                                if (parts.Length != 6 || parts[0] != "W") continue;
                                if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) continue;
                                if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) continue;
                                if (!double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var w)) continue;
                                if (!double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)) continue;
                                pageRef.Words.Add(new OcrWord { Text = parts[1], X = x, Y = y, Width = w, Height = h });
                            }

                            pageRef.Text = body[(marker + 5)..];
                        }
                    }
                }
            }
            catch (Exception)
            {
                // кэш недоступен — просто распознаем заново
            }

            // Старый кэш без слов: текст есть, но невидимый слой не построить — читаем заново.
            var needsOcr = string.IsNullOrEmpty(pageRef.Text) || (!cacheHadWords && !pageRef.HasTextLayer);
            var bestScore = -1;
            byte[]? bestImage = null;
            var bestWidth = actualWidth;
            var bestHeight = actualHeight;
            var bestWords = new List<OcrWord>();

            foreach (var angle in Angles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (rotated, rotatedWidth, rotatedHeight) = Rotate(raw, actualWidth, actualHeight, angle);

                if (!needsOcr)
                    continue;

                var (text, words) = RecognizeWithWords(rotated, rotatedWidth, rotatedHeight);
                var score = Score(text);
                if (score > bestScore || (score == bestScore && text.Length > pageRef.Text.Length))
                {
                    bestScore = score;
                    pageRef.Angle = angle;
                    pageRef.Text = text;
                    bestImage = rotated;
                    bestWidth = rotatedWidth;
                    bestHeight = rotatedHeight;
                    bestWords = words;
                }
            }

            if (!needsOcr || bestImage == null)
            {
                var (defaultImage, defaultWidth, defaultHeight) = Rotate(raw, actualWidth, actualHeight, pageRef.Angle);
                bestImage = defaultImage;
                bestWidth = defaultWidth;
                bestHeight = defaultHeight;
            }

            if (needsOcr)
            {
                pageRef.Words.AddRange(bestWords);
            }

            pageRef.ImageWidth = bestWidth;
            pageRef.ImageHeight = bestHeight;

            if (needsOcr)
            {
                try
                {
                    var cache = new StringBuilder();
                    cache.Append("ANGLE=").Append(pageRef.Angle).Append('\n');
                    foreach (var word in pageRef.Words)
                    {
                        cache.Append("W\t").Append(word.Text.Replace('\t', ' ')).Append('\t')
                            .Append(word.X.ToString(CultureInfo.InvariantCulture)).Append('\t')
                            .Append(word.Y.ToString(CultureInfo.InvariantCulture)).Append('\t')
                            .Append(word.Width.ToString(CultureInfo.InvariantCulture)).Append('\t')
                            .Append(word.Height.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    }

                    cache.Append("---\n").Append(pageRef.Text);
                    File.WriteAllText(cachePath, cache.ToString(), Encoding.UTF8);
                }
                catch (Exception)
                {
                    // кэш недоступен — не критично
                }
            }

            // страницы без кириллицы дополнительно читаем английским и китайским движками
            if (bestImage != null && _extraEngines.Count > 0 && !hasTextLayer && !HasCyrillic(pageRef.Text))
            {
                foreach (var extraEngine in _extraEngines)
                {
                    var extraText = Recognize(extraEngine, bestImage, bestWidth, bestHeight);
                    if (extraText.Length > 10)
                        pageRef.Text = pageRef.Text.Length == 0 ? extraText : pageRef.Text + "\n" + extraText;
                }
            }

            if (_containerEngine != null && !ContainerValidator.IsValid(ContainerValidator.FindInText(pageRef.Text)))
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var cropText = RecognizeContainerCrop(_containerEngine, pdfPath, index, pageRef.Angle);
                var (code, candidates) = ContainerValidator.ParseCrop(cropText);
                pageRef.ContainerOverride = code;
                pageRef.ContainerCropCandidates = candidates;
                log?.Report($"Резервный OCR контейнера, стр. {pageNumber}: {timer.ElapsedMilliseconds} мс");
            }

            pageRef.HasStamp = DetectStamp(bestImage, bestWidth, bestHeight);

            var jpegPath = Path.Combine(tempDir, $"{fileHash}_p{pageNumber}.jpg");
            SaveJpeg(bestImage, bestWidth, bestHeight, jpegPath);
            pageRef.ImagePath = jpegPath;

            log?.Report($"{Path.GetFileName(pdfPath)} — страница {pageNumber}");
            pages.Add(pageRef);
        }

        return pages;
    }

    private static (int Width, int Height) PageSize(string pdfPath, int targetWidth)
    {
        double aspect = 2340.0 / 1696.0;
        try
        {
            using var probe = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(100, 100));
            if (probe.GetPageCount() > 0)
            {
                using var page = probe.GetPageReader(0);
                var widthInPoints = page.GetPageWidth();
                var heightInPoints = page.GetPageHeight();
                if (widthInPoints > 0 && heightInPoints > 0)
                    aspect = heightInPoints / (double)widthInPoints;
            }
        }
        catch (Exception)
        {
            // оставляем пропорции A4
        }

        return (targetWidth, (int)Math.Round(targetWidth * aspect));
    }

    private string Recognize(byte[] bgra, int width, int height) =>
        _engine == null
            ? throw _engineError!
            : Recognize(_engine, bgra, width, height);

    /// <summary>Распознавание с координатами слов: из них строится невидимый слой для поиска.</summary>
    private (string Text, List<OcrWord> Words) RecognizeWithWords(byte[] bgra, int width, int height)
    {
        if (_engine == null) throw _engineError!;
        try
        {
            using var software = ToSoftwareBitmap(bgra, width, height);
            var result = _engine.RecognizeAsync(software).AsTask().GetAwaiter().GetResult();
            var words = new List<OcrWord>();
            foreach (var line in result.Lines)
                foreach (var word in line.Words)
                {
                    var rect = word.BoundingRect;
                    words.Add(new OcrWord
                    {
                        Text = word.Text,
                        X = rect.X,
                        Y = rect.Y,
                        Width = rect.Width,
                        Height = rect.Height,
                    });
                }

            return (result.Text ?? "", words);
        }
        catch (Exception)
        {
            return ("", new List<OcrWord>());
        }
    }
    private static string Recognize(OcrEngine engine, byte[] bgra, int width, int height)
    {
        try
        {
            using var software = ToSoftwareBitmap(bgra, width, height);
            var result = engine.RecognizeAsync(software).AsTask().GetAwaiter().GetResult();
            return result.Text ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    public static string RetryContainerCrop(PageRef page)
    {
        try
        {
            var engine = OcrEngine.TryCreateFromLanguage(new Language("en-US"));
            if (engine == null) return "";
            return ContainerValidator.ParseCrop(
                RecognizeContainerCrop(engine, page.SourcePath, page.Index - 1, page.Angle)).Code;
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Рендер полосы контейнера в PNG (серый) для независимого чтения моделями.</summary>
    public static byte[] RenderCropPng(string pdfPath, int index, int angle, int dpi = 400)
    {
        using var reader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(dpi / 72d));
        using var page = reader.GetPageReader(index);
        var (raw, width, height) = Rotate(page.GetImage(), page.GetPageWidth(), page.GetPageHeight(), angle);
        var left = (int)Math.Floor(width * 0.05);
        var top = (int)Math.Floor(height * 0.565);
        var cropWidth = (int)Math.Ceiling(width * 0.50) - left;
        var cropHeight = (int)Math.Ceiling(height * 0.665) - top;
        if (cropWidth <= 0 || cropHeight <= 0) return Array.Empty<byte>();

        const int padding = 30;
        var scale = Math.Min(3d, 2048d / Math.Max(cropWidth, cropHeight));
        var scaledWidth = (int)Math.Floor(cropWidth * scale);
        var scaledHeight = (int)Math.Floor(cropHeight * scale);
        var outputWidth = scaledWidth + 2 * padding;
        var outputHeight = scaledHeight + 2 * padding;
        var gray = new byte[outputWidth * outputHeight];
        Array.Fill(gray, (byte)255);

        var columns = LanczosWeights(cropWidth, scaledWidth, scale);
        var rows = LanczosWeights(cropHeight, scaledHeight, scale);
        var horizontal = new byte[cropHeight, scaledWidth];
        for (var y = 0; y < cropHeight; y++)
        for (var x = 0; x < scaledWidth; x++)
        {
            double value = 0;
            foreach (var (position, weight) in columns[x])
            {
                var offset = ((top + y) * width + left + position) * 4;
                value += weight * (299 * raw[offset + 2] + 587 * raw[offset + 1] + 114 * raw[offset]) / 1000;
            }
            horizontal[y, x] = GrayByte(value);
        }
        for (var y = 0; y < scaledHeight; y++)
        for (var x = 0; x < scaledWidth; x++)
        {
            double value = 0;
            foreach (var (position, weight) in rows[y]) value += weight * horizontal[position, x];
            gray[(y + padding) * outputWidth + x + padding] = GrayByte(value);
        }
        return PngGray.Encode(gray, outputWidth, outputHeight);
    }

    private static string RecognizeContainerCrop(OcrEngine engine, string pdfPath, int index, int angle)
    {
        try
        {
            using var reader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(400d / 72));
            using var page = reader.GetPageReader(index);
            var (raw, width, height) = Rotate(page.GetImage(), page.GetPageWidth(), page.GetPageHeight(), angle);
            var left = (int)Math.Floor(width * 0.05);
            var top = (int)Math.Floor(height * 0.565);
            var cropWidth = (int)Math.Ceiling(width * 0.50) - left;
            var cropHeight = (int)Math.Ceiling(height * 0.665) - top;
            if (cropWidth <= 0 || cropHeight <= 0) return "";

            const int padding = 30;
            var scale = Math.Min(3d, (OcrEngine.MaxImageDimension - 2d * padding) / Math.Max(cropWidth, cropHeight));
            if (scale <= 0) return "";
            var scaledWidth = (int)Math.Floor(cropWidth * scale);
            var scaledHeight = (int)Math.Floor(cropHeight * scale);
            var outputWidth = scaledWidth + 2 * padding;
            var outputHeight = scaledHeight + 2 * padding;
            var output = new byte[outputWidth * outputHeight * 4];
            Array.Fill(output, (byte)255);

            var columns = LanczosWeights(cropWidth, scaledWidth, scale);
            var rows = LanczosWeights(cropHeight, scaledHeight, scale);
            var horizontal = new byte[cropHeight, scaledWidth];
            for (var y = 0; y < cropHeight; y++)
            for (var x = 0; x < scaledWidth; x++)
            {
                double gray = 0;
                foreach (var (position, weight) in columns[x])
                {
                    var offset = ((top + y) * width + left + position) * 4;
                    gray += weight * (299 * raw[offset + 2] + 587 * raw[offset + 1] + 114 * raw[offset]) / 1000;
                }
                horizontal[y, x] = GrayByte(gray);
            }
            for (var y = 0; y < scaledHeight; y++)
            for (var x = 0; x < scaledWidth; x++)
            {
                double gray = 0;
                foreach (var (position, weight) in rows[y])
                    gray += weight * horizontal[position, x];
                var offset = ((y + padding) * outputWidth + x + padding) * 4;
                output[offset] = output[offset + 1] = output[offset + 2] = GrayByte(gray);
            }
            return Recognize(engine, output, outputWidth, outputHeight);
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static byte GrayByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    private static (int Position, double Weight)[][] LanczosWeights(int length, int scaledLength, double scale)
    {
        var table = new (int, double)[scaledLength][];
        for (var output = 0; output < scaledLength; output++)
        {
            var center = (output + 0.5) / scale - 0.5;
            var first = Math.Max(0, (int)Math.Ceiling(center - 3));
            var last = Math.Min(length - 1, (int)Math.Floor(center + 3));
            var samples = new (int Position, double Weight)[last - first + 1];
            double total = 0;
            for (var position = first; position <= last; position++)
            {
                var distance = (center - position) * Math.PI;
                var weight = distance == 0 ? 1 :
                    Math.Sin(distance) * Math.Sin(distance / 3) / (distance * distance / 3);
                samples[position - first] = (position, weight);
                total += weight;
            }
            for (var i = 0; i < samples.Length; i++)
                samples[i].Weight /= total;
            table[output] = samples;
        }
        return table;
    }


    private static bool HasCyrillic(string text) =>
        text.Any(ch => ch is >= 'А' and <= 'я');

    private static SoftwareBitmap ToSoftwareBitmap(byte[] bgra, int width, int height)
    {
        using var writer = new DataWriter();
        writer.WriteBytes(bgra);
        var buffer = writer.DetachBuffer();
        return SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, width, height,
            BitmapAlphaMode.Premultiplied);
    }

    /// <summary>Поворот BGRA-буфера по часовой стрелке на 0/90/180/270 градусов.</summary>
    private static (byte[] Data, int Width, int Height) Rotate(byte[] source, int width, int height, int angle)
    {
        if (angle == 0) return (source, width, height);

        var stride = 4;
        if (angle == 180)
        {
            var result = new byte[source.Length];
            var pixels = width * height;
            for (var i = 0; i < pixels; i++)
                System.Buffer.BlockCopy(source, i * stride, result, (pixels - 1 - i) * stride, stride);
            return (result, width, height);
        }

        var targetWidth = height;
        var targetHeight = width;
        var rotated = new byte[source.Length];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sourceIndex = (y * width + x) * stride;
                int targetX, targetY;
                if (angle == 90)
                {
                    targetX = height - 1 - y;
                    targetY = x;
                }
                else
                {
                    targetX = y;
                    targetY = width - 1 - x;
                }

                var targetIndex = (targetY * targetWidth + targetX) * stride;
                System.Buffer.BlockCopy(source, sourceIndex, rotated, targetIndex, stride);
            }
        }

        return (rotated, targetWidth, targetHeight);
    }

    private static void SaveJpeg(byte[] bgra, int width, int height, string path)
    {
        try
        {
            using var software = ToSoftwareBitmap(bgra, width, height);
            using var stream = new InMemoryRandomAccessStream();
            var properties = new BitmapPropertySet
            {
                { "ImageQuality", new BitmapTypedValue(0.88f, PropertyType.Single) },
            };
            var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, properties)
                .AsTask().GetAwaiter().GetResult();
            encoder.SetSoftwareBitmap(software);
            encoder.FlushAsync().AsTask().GetAwaiter().GetResult();

            stream.Seek(0);
            var bytes = new byte[stream.Size];
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            reader.LoadAsync((uint)stream.Size).AsTask().GetAwaiter().GetResult();
            reader.ReadBytes(bytes);
            File.WriteAllBytes(path, bytes);
        }
        catch (Exception)
        {
            // если изображение не удалось сохранить — файл не попадёт в PDF
        }
    }

    /// <summary>Красная печать: доля «красных» пикселей выше порога.</summary>
    private static bool DetectStamp(byte[] bgra, int width, int height)
    {
        long red = 0;
        var pixels = (long)width * height;
        if (pixels <= 0) return false;

        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var b = bgra[i];
            var g = bgra[i + 1];
            var r = bgra[i + 2];
            if (r > 100 && r - g > 35 && r - b > 35) red++;
        }

        return red / (double)pixels > 0.0012;
    }

    private static int Score(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var low = text.ToLowerInvariant();

        // ключевые слова — только целыми словами, иначе «мусор» от неверного поворота даёт ложные попадания
        var score = Keywords.Count(keyword =>
            System.Text.RegularExpressions.Regex.IsMatch(low, $@"\b{System.Text.RegularExpressions.Regex.Escape(keyword)}")) * 3;

        // частые короткие слова — надёжный признак читаемого русского текста
        var common = System.Text.RegularExpressions.Regex.Matches(low, @"\b(и|в|на|не|от|по|для|с|из|к|при|о)\b").Count;
        score += Math.Min(common, 12);
        return score;
    }

    private static string HashFile(string path)
    {
        using var sha = System.Security.Cryptography.SHA1.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }
}

