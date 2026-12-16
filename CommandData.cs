using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LabelPrinterConsole;

internal static partial class CommandData
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    [GeneratedRegex(@"(\\*)<(ESC|STX|ETX|CR|LF)>")]
    private static partial Regex Control();

    public static string FormatSbpl(string source) => Control().Replace(source, match =>
        match.Index > 0 && match.Groups[2].Value == "ESC" && match.Groups[1].Length % 2 == 0
            ? match.Groups[1].Value + "\n<ESC>"
            : match.Value);

    public static string CompactSbpl(string source) => source
        .Replace("\r\n<ESC>", "<ESC>").Replace("\n<ESC>", "<ESC>");

    public static byte[] Encode(string source, bool sbpl)
    {
        if (!sbpl) return Utf8.GetBytes(source);
        string expanded = Control().Replace(source, match =>
        {
            int slashes = match.Groups[1].Length;
            string token = match.Groups[2].Value;
            string value = slashes % 2 == 1 ? $"<{token}>" : token switch
            {
                "ESC" => "\x1b", "STX" => "\x02", "ETX" => "\x03",
                "CR" => "\r", "LF" => "\n", _ => throw new InvalidOperationException()
            };
            return new string('\\', slashes / 2) + value;
        });
        return Utf8.GetBytes(expanded);
    }

    public static string Hex(byte[] bytes)
    {
        var output = new StringBuilder();
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0) output.Append(i % 16 == 0 ? "\n" : " ");
            output.Append(bytes[i].ToString("X2"));
        }
        return output.ToString();
    }

    public static string Read(string path)
    {
        ReadOnlySpan<byte> data = File.ReadAllBytes(path);
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[3..];
        try { return Utf8.GetString(data); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("文件含无效 UTF-8 数据，请先确认文件编码。", ex);
        }
    }

    public static void Save(string path, string source) => File.WriteAllBytes(path, Utf8.GetBytes(source));
}

internal sealed record Preset(string Group, string Name, string Hint, string Code);

internal static class Presets
{
    public static Preset[] Load(bool sbpl)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Presets", sbpl ? "SBPL.json" : "ZPL.json");
        var items = JsonSerializer.Deserialize<Preset[]>(CommandData.Read(file));
        if (items is not { Length: > 0 } || items.Any(p => p == null ||
            string.IsNullOrWhiteSpace(p.Group) || string.IsNullOrWhiteSpace(p.Name) ||
            string.IsNullOrWhiteSpace(p.Hint) || string.IsNullOrWhiteSpace(p.Code)))
            throw new InvalidDataException($"请检查 {file}，每项需填写 Group、Name、Hint、Code。");
        return items;
    }
}

internal sealed record Preferences(bool Network, string? Printer, string Address, string Port, bool Sbpl)
{
    public static string FileName => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LabelPrinterConsole", "settings.json");

    public static Preferences Read(string path) =>
        JsonSerializer.Deserialize<Preferences>(CommandData.Read(path)) ?? throw new JsonException("设置为空");

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Environment.ProcessId + ".tmp";
        CommandData.Save(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, true);
    }
}
