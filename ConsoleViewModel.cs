using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace LabelPrinterConsole;

internal sealed record LogItem(string Time, string Message, bool Error);

internal sealed class ConsoleViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public ObservableCollection<LogItem> Logs { get; } = [];
    public void Log(string message, bool error = false)
    {
        Logs.Insert(0, new(DateTime.Now.ToString("HH:mm:ss"), message, error));
        if (Logs.Count > 250) Logs.RemoveAt(Logs.Count - 1);
    }

    public bool Network
    {
        get;
        set { field = value; Notify(); Notify(nameof(Local)); }
    }
    public bool Local => !Network;
    public string Address { get; set; } = "";
    public string Port { get; set; } = "9100";
    public string? Printer { get; set; }
    public string[] Printers { get; private set; } = [];
    public bool Refreshing { get; private set; }
    public bool CanRefresh => !Refreshing;
    public bool Busy
    {
        get;
        private set { field = value; Notify(); Notify(nameof(Ready)); Notify(nameof(CanSend)); Notify(nameof(SendLabel)); }
    }
    public bool Ready => !Busy;
    public bool ShowReply
    {
        get;
        set { field = value; Notify(); Notify(nameof(ShowLogs)); }
    }
    public bool ShowLogs => !ShowReply;
    public string Reply { get; private set; } = "";
    public string ReplyStatus { get; private set; } = "选择 TCP/IP，发送 ^HW 查询目录";
    private void SetReply(string status, string text = "")
    {
        ReplyStatus = status;
        Reply = text;
        Notify(nameof(ReplyStatus)); Notify(nameof(Reply));
        ShowReply = true;
    }

    private int queryCount;
    public string SendLabel => Busy ? "处理中…" : queryCount > 0 ? "查询目录" : "发送指令";
    public bool CanSend => Ready && Bytes.Length > 0 && !string.IsNullOrWhiteSpace(Source);
    public int Protocol
    {
        get;
        set
        {
            if (field == value || value is not (0 or 1)) return;
            field = value;
            Notify(); Notify(nameof(Sbpl)); Notify(nameof(Help));
            LoadPresets();
            if (Selected is { } current && !Dirty && FilePath is null)
            {
                var match = Items.FirstOrDefault(p => p.Group == current.Group && p.Name == current.Name);
                if (match != null)
                {
                    UsePreset(match);
                    return;
                }
            }
            UpdateBytes();
            Notify(nameof(Hint));
            if (Selected != null || Source.Length > 0)
            {
                string reason = Dirty ? "当前指令已修改" : FilePath != null ? "正在编辑文件" :
                    Selected != null ? "未找到对应预设" : "当前为手写指令";
                Log($"已切换至 {Language}。{reason}，已保留原文。请核对指令与设备模式。");
            }
        }
    }
    public bool Sbpl => Protocol == 1;
    public string Language => Sbpl ? "SBPL" : "ZPL / SZPL";
    private bool formattedSbpl;
    public string Help => Sbpl && formattedSbpl
        ? "SBPL · <ESC> 前的排版换行不发送。需要实际换行请插入 <CR> 或 <LF>。"
        : Sbpl
        ? "SBPL · 需设备支持 RG / RH 和相应字库。使用 \\<ESC> 输出字面量。"
        : "ZPL / SZPL · UTF-8 仍需匹配字库。SZPL 对部分 ZPL 指令的支持因固件而异。";
    public Preset[] Items { get; private set; } = [];
    public Preset? Selected { get; private set; }
    public string? FilePath { get; private set; }
    private string baseline = "";
    private int? originalProtocol;
    public string Title => (FilePath != null ? Path.GetFileName(FilePath) : Selected?.Name ?? "未命名") +
        (Dirty ? "  • 已修改" : "");
    public bool Dirty => baseline != Source;
    public string Hint => originalProtocol != null && Protocol != originalProtocol
        ? "当前内容来自另一指令集，未做协议转换。请核对原文、控制字符和 HEX 后再发送。"
        : Selected?.Hint ?? (formattedSbpl
            ? "已按 <ESC> 分行显示。保存时自动去除指令间的排版换行。"
            : "可粘贴完整指令，或从左侧加载预设。发送时保留所有换行，不自动追加结束符。");

    public string Source
    {
        get;
        set
        {
            field = value;
            UpdateBytes();
            Notify(); Notify(nameof(Title));
        }
    } = "";

    internal byte[] Bytes { get; private set; } = [];
    private string? encodingError;
    public string ByteCount => encodingError ?? $"{Bytes.Length:N0} 字节";
    public bool ShowHex
    {
        get;
        set { field = value; Notify(); Notify(nameof(Hex)); }
    }
    public string Hex => ShowHex ? CommandData.Hex(Bytes) : "";

    private void UpdateBytes()
    {
        queryCount = 0;
        if (!Sbpl)
        {
            for (int i = Source.IndexOf("^HW", StringComparison.Ordinal); i >= 0;
                 i = Source.IndexOf("^HW", i + 3, StringComparison.Ordinal))
                queryCount++;
        }
        Notify(nameof(SendLabel));
        try
        {
            Bytes = CommandData.Encode(Sbpl && formattedSbpl ? CommandData.CompactSbpl(Source) : Source, Sbpl);
            encodingError = null;
        }
        catch (EncoderFallbackException)
        {
            Bytes = [];
            encodingError = "字符无效，请检查原文";
        }
        Notify(nameof(ByteCount)); Notify(nameof(Hex)); Notify(nameof(CanSend));
    }

    public ConsoleViewModel(bool restore = true)
    {
        if (restore && File.Exists(Preferences.FileName))
        {
            try
            {
                var p = Preferences.Read(Preferences.FileName);
                Network = p.Network;
                Printer = p.Printer;
                Address = p.Address ?? "";
                Port = p.Port ?? "9100";
                Protocol = p.Sbpl ? 1 : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            { Log("设置读取失败，使用默认设置。" + ex.Message, true); }
        }
        if (!Sbpl) LoadPresets();
        if (Items.FirstOrDefault() is { } first) UsePreset(first);
    }

    public void LoadPresets()
    {
        try { Items = Presets.Load(Sbpl); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Items = [];
            Log("预设加载失败，仍可手动输入。" + ex.Message, true);
        }
        Notify(nameof(Items));
    }

    public void UsePreset(Preset preset)
    {
        Replace(preset.Code, preset, null, Protocol);
        Log($"已加载 {Language} · {preset.Name}");
    }

    public void Open(string path)
    {
        int? origin = Path.GetExtension(path).ToLowerInvariant() switch
        { ".sbpl" => 1, ".zpl" => 0, _ => null };
        Replace(CommandData.Read(path), null, path, origin);
        Log("已打开 " + path);
    }

    public void Clear() => Replace("", null, null, null);

    private void Replace(string text, Preset? preset, string? file, int? origin)
    {
        // Only add display breaks to compact SBPL. Preserve raw line endings in user files.
        formattedSbpl = origin == 1 && (preset != null || Sbpl) && text.StartsWith("<ESC>")
            && !text.Contains('\r') && !text.Contains('\n');
        if (formattedSbpl) text = CommandData.FormatSbpl(text);
        Selected = preset;
        FilePath = file;
        originalProtocol = origin;
        baseline = text;
        ShowHex = false;
        Source = text;
        Notify(nameof(Hint)); Notify(nameof(Selected)); Notify(nameof(Help));
    }

    public void Save(string path)
    {
        CommandData.Save(path, formattedSbpl ? CommandData.CompactSbpl(Source) : Source);
        FilePath = path;
        baseline = Source;
        Notify(nameof(Title));
        Log("已保存 " + path);
    }

    public async Task RefreshAsync()
    {
        if (Refreshing) return;
        Refreshing = true;
        Notify(nameof(CanRefresh));
        try
        {
            string[] names = await Task.Run(RawTransport.GetPrinters);
            var prior = Printer;
            Printers = names;
            Notify(nameof(Printers));
            Printer = names.FirstOrDefault(n => n == prior);
            Notify(nameof(Printer));
            if (!string.IsNullOrEmpty(prior) && Printer == null)
                Log($"未找到上次选择的队列 {prior}，请重新选择。", true);
            else Log($"发现 {names.Length} 个 Windows 打印队列。提交后请检查实际出纸。");
        }
        catch (IOException ex) { Log(ex.Message, true); }
        finally { Refreshing = false; Notify(nameof(CanRefresh)); }
    }

    public event Action<string>? PrinterSelectionRequired;

    public async Task DispatchAsync(bool test = false)
    {
        if (Busy || (!test && !CanSend)) return;
        int frames = test ? 0 : queryCount;
        if (frames > 0 && Local)
        {
            const string hint = "本地 RAW 队列无法读取 ^HW 回包，请切换到 TCP/IP 直连。未发送指令。";
            SetReply(hint);
            Log(hint);
            return;
        }
        ShowReply = false;
        if (Local && string.IsNullOrWhiteSpace(Printer))
        {
            const string prompt = "请先选择本地打印机，再发送指令。";
            Log(prompt);
            PrinterSelectionRequired?.Invoke(prompt);
            return;
        }
        Busy = true;
        var bytes = Bytes;
        var watch = Stopwatch.StartNew();
        string target = Network ? $"{Address}:{Port}" : Printer ?? "未选择队列";
        string details = $"{target} · {Language} · {(test ? 0 : bytes.Length)} 字节";
        try
        {
            if (frames > 0)
            {
                SetReply($"{target} · 正在查询目录…");
                var reply = await new TcpTransport(Address, Port).QueryAsync(bytes, frames, CancellationToken.None);
                string status = reply.Warning == null ? "已收到目录" :
                    reply.Warning + (reply.Count == 0 ? "，未收到回包" : "，回包可能不完整");
                SetReply($"{target} · {status} · {reply.Count} 字节", reply.Text);
                Log($"{status} · {details} · 接收 {reply.Count} 字节 · {watch.ElapsedMilliseconds} ms", reply.Warning != null);
                return;
            }
            IPrinterTransport transport = Network ? new TcpTransport(Address, Port) : new RawTransport(Printer ?? "");
            string result = test && transport is TcpTransport tcp
                ? await tcp.TestAsync(CancellationToken.None)
                : test ? throw new ArgumentException("请先选择 TCP/IP。")
                : await transport.SendAsync(bytes, CancellationToken.None);
            Log($"{result}   ·   {details} · {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or TimeoutException or System.Net.Sockets.SocketException)
        {
            if (frames > 0) SetReply($"{target} · 查询失败，{ex.Message}");
            Log($"{(test ? "连接测试失败" : frames > 0 ? "查询失败" : "发送失败")} · {details} · {watch.ElapsedMilliseconds} ms   {ex.Message}", true);
        }
        finally { Busy = false; }
    }
}
