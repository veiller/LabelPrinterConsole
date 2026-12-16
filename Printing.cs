using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace LabelPrinterConsole;

internal interface IPrinterTransport
{
    Task<string> SendAsync(byte[] bytes, CancellationToken token);
}

internal sealed class TcpTransport : IPrinterTransport
{
    private readonly IPEndPoint endpoint;
    public TcpTransport(string address, string port)
    {
        address = address.Trim();
        if (!IPAddress.TryParse(address, out var ip) ||
            (ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != address))
            throw new ArgumentException("请输入完整、有效的 IP 地址，例如 192.168.1.20。");
        if (!int.TryParse(port, out int number) || number is < 1 or > 65535)
            throw new ArgumentException("端口必须是 1 至 65535 之间的整数。");
        endpoint = new(ip, number);
    }

    public async Task<string> TestAsync(CancellationToken token)
    {
        await ExecuteAsync(null, 0, token);
        return "TCP 端口可连接，未发送数据";
    }

    public async Task<string> SendAsync(byte[] bytes, CancellationToken token)
    {
        await ExecuteAsync(bytes, 0, token);
        return "TCP 数据已发送";
    }

    public async Task<DirectoryReply> QueryAsync(byte[] bytes, int frames, CancellationToken token)
    {
        if (frames < 1) throw new ArgumentOutOfRangeException(nameof(frames));
        return (await ExecuteAsync(bytes, frames, token))!;
    }

    private async Task<DirectoryReply?> ExecuteAsync(byte[]? bytes, int frames, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var client = new TcpClient(endpoint.AddressFamily);
        var stage = "连接";
        try
        {
            await client.ConnectAsync(endpoint, timeout.Token);
            if (bytes is null) return null;
            stage = "写入";
            var stream = client.GetStream();
            ReadOnlyMemory<byte> pending = bytes;
            while (!pending.IsEmpty)
            {
                int length = Math.Min(pending.Length, 64 * 1024);
                await stream.WriteAsync(pending[..length], timeout.Token).ConfigureAwait(false);
                pending = pending[length..];
            }
            if (frames == 0) return null;
            return await DirectoryReply.ReadAsync(stream, frames, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"TCP {stage}超时（总计 5 秒），请检查网络、端口和设备状态。");
        }
        catch (SocketException ex)
        {
            throw new IOException($"TCP {stage}失败（{ex.ErrorCode}）{ex.Message}", ex);
        }
    }
}

internal sealed record DirectoryReply(string Text, int Count, string? Warning)
{
    // Zebra ^HW replies are ASCII frames. A read can contain a fraction of a frame or several frames.
    public static async Task<DirectoryReply> ReadAsync(Stream stream, int frames, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        const int limit = 1024 * 1024;
        var buffer = new byte[8192];
        using var data = new MemoryStream();
        bool inside = false;
        DirectoryReply Finish(string? warning)
        {
            string text = Encoding.ASCII.GetString(data.GetBuffer(), 0, (int)data.Length)
                .Replace("\x02", "").Replace("\x03", "\n").Trim('\r', '\n');
            return new(text, (int)data.Length, warning);
        }
        try
        {
            while (data.Length < limit)
            {
                int size = Math.Min(buffer.Length, limit - (int)data.Length);
                int count = await stream.ReadAsync(buffer.AsMemory(0, size), deadline.Token).ConfigureAwait(false);
                if (count == 0) return Finish("打印机已关闭连接");
                for (int i = 0; i < count; i++)
                {
                    if (buffer[i] == 0x02) inside = true;
                    if (buffer[i] != 0x03 || !inside) continue;
                    inside = false;
                    if (--frames == 0)
                    {
                        data.Write(buffer, 0, i + 1);
                        return Finish(null);
                    }
                }
                data.Write(buffer, 0, count);
            }
            return Finish("回包达到 1 MiB 上限");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Finish("等待回包超时（5 秒）");
        }
        catch (IOException ex) { return Finish("读取中断，" + ex.Message); }
    }
}

internal sealed class RawTransport(string printer) : IPrinterTransport
{
    private const string Spooler = "winspool.drv";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        public string Name;
        public string? Output;
        public string Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo4
    {
        public IntPtr Name;
        public IntPtr Server;
        public uint Attributes;
    }

    [DllImport(Spooler, EntryPoint = "EnumPrintersW", SetLastError = true)]
    private static extern bool EnumPrinters(uint flags, IntPtr name, uint level, IntPtr buffer,
        uint size, out uint needed, out uint count);
    [DllImport(Spooler, EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
    [DllImport(Spooler, EntryPoint = "StartDocPrinterW", SetLastError = true)]
    private static extern uint StartDocPrinter(IntPtr handle, uint level, ref DocInfo info);
    [DllImport(Spooler, SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr handle);
    [DllImport(Spooler, SetLastError = true)]
    private static extern bool WritePrinter(IntPtr handle, byte[] bytes, int length, out int written);
    [DllImport(Spooler, SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr handle);
    [DllImport(Spooler, SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr handle);
    [DllImport(Spooler)]
    private static extern bool AbortPrinter(IntPtr handle);
    [DllImport(Spooler)]
    private static extern bool ClosePrinter(IntPtr handle);

    private static IOException Error(string stage)
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        return new IOException($"{stage}失败（Windows {error.NativeErrorCode}）{error.Message}", error);
    }

    public static string[] GetPrinters()
    {
        const uint flags = 2 | 4; // PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS
        if (!EnumPrinters(flags, 0, 4, 0, 0, out uint size, out _) &&
            Marshal.GetLastWin32Error() != 122)
            throw Error("获取队列大小");
        if (size == 0) return [];
        var buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            if (!EnumPrinters(flags, 0, 4, buffer, size, out _, out var count))
                throw Error("读取打印队列");
            var names = new List<string>();
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<PrinterInfo4>(buffer + i * Marshal.SizeOf<PrinterInfo4>());
                if (Marshal.PtrToStringUni(info.Name) is { Length: > 0 } name) names.Add(name);
            }
            return names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal delegate bool WriteCall(IntPtr handle, byte[] bytes, int length, out int written);

    internal static void WritePayload(IntPtr handle, byte[] bytes, WriteCall write)
    {
        if (!write(handle, bytes, bytes.Length, out int written)) throw Error("写入打印队列");
        if (written != bytes.Length) throw new IOException($"仅写入 {written}/{bytes.Length} 字节，请检查队列。");
    }

    // The WinSpool calls can block. Keep the entire job on one worker and never retry a short write.
    public Task<string> SendAsync(byte[] bytes, CancellationToken token) => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(printer)) throw new ArgumentException("请先选择本地打印队列。");
        if (!OpenPrinter(printer, out var handle, 0)) throw Error("打开打印队列");
        bool started = false;
        try
        {
            token.ThrowIfCancellationRequested();
            var info = new DocInfo { Name = "LabelPrinterConsole", Type = "RAW" };
            var id = StartDocPrinter(handle, 1, ref info);
            if (id == 0) throw Error("创建 RAW 作业");
            started = true;
            if (!StartPagePrinter(handle)) throw Error("创建打印页");
            token.ThrowIfCancellationRequested();
            WritePayload(handle, bytes, WritePrinter);
            if (!EndPagePrinter(handle)) throw Error("结束打印页");
            if (!EndDocPrinter(handle)) throw Error("提交打印作业");
            started = false;
            return $"已提交打印队列（作业 #{id}）";
        }
        finally
        {
            if (started) AbortPrinter(handle);
            ClosePrinter(handle);
        }
    }, token);
}
