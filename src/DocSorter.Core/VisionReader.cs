using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DocSorter.Core;

/// <summary>Независимое чтение контейнера с картинки полосы несколькими моделями.</summary>
public static class VisionReader
{
    private const string Prompt =
        "На изображении фрагмент транспортного документа. Найди строку с номером контейнера " +
        "(4 латинские буквы и 7 цифр, рядом может стоять P и код типа вроде 45G1 или 40G1). " +
        "Верни ТОЛЬКО этот номер без пробелов, дефисов и пояснений. Если номера нет — верни NO.";

    public static string Read(VisionSettings settings, byte[] png, string model)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var payload = new
            {
                model,
                stream = false,
                think = false,
                options = new { num_predict = 40 },
                messages = new[]
                {
                    new
                    {
                        role = "user",
                        content = Prompt,
                        images = new[] { Convert.ToBase64String(png) },
                    },
                },
            };
            var body = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var response = client.PostAsync(settings.Endpoint.TrimEnd('/') + "/api/chat", body)
                .GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode) return "";
            using var stream = response.Content.ReadAsStream();
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("message", out var message)) return "";
            if (!message.TryGetProperty("content", out var content)) return "";
            return ExtractCode(content.GetString() ?? "");
        }
        catch (Exception error)
        {
            return "#ERR:" + error.Message;
        }
    }

    public static (string Code, int Agree, int Asked) Consensus(VisionSettings settings, byte[] png)
    {
        var answers = new List<string>();
        foreach (var model in settings.Models)
        {
            var code = Read(settings, png, model);
            if (code.Length > 0) answers.Add(code);
        }
        var top = answers.GroupBy(code => code)
            .OrderByDescending(group => group.Count())
            .FirstOrDefault();
        if (top is null) return ("", 0, answers.Count);
        return (top.Key, top.Count(), answers.Count);
    }

    private static string ExtractCode(string text)
    {
        var match = Regex.Match(text.ToUpperInvariant(), "[A-Z]{4}\\s?\\d{7}");
        if (!match.Success) return "";
        return Regex.Replace(match.Value, "\\s", "");
    }
}

/// <summary>Минимальный PNG-энкодер для оттенков серого (без внешних библиотек).</summary>
public static class PngGray
{
    public static byte[] Encode(byte[] gray, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        var header = new byte[13];
        WriteInt(header, 0, width);
        WriteInt(header, 4, height);
        header[8] = 8;   // бит на канал
        header[9] = 0;   // оттенки серого
        header[10] = 0;
        header[11] = 0;
        header[12] = 0;
        WriteChunk(output, "IHDR", header);

        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            raw.Write(gray, y * width, width);
        }

        using var compressed = new MemoryStream();
        using (var deflate = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(deflate);
        }
        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    private static void WriteInt(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        stream.Write(length);

        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);

        var crc = Crc32(typeBytes, data);
        var crcBytes = new byte[4];
        WriteInt(crcBytes, 0, unchecked((int)crc));
        stream.Write(crcBytes);
    }

    private static uint Crc32(byte[] first, byte[] second)
    {
        var table = CrcTable();
        uint crc = 0xFFFFFFFF;
        foreach (var value in first) crc = table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        foreach (var value in second) crc = table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFF;
    }

    private static uint[]? _table;

    private static uint[] CrcTable()
    {
        if (_table is not null) return _table;
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return _table = table;
    }
}
