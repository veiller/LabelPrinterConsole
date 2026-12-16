using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LabelPrinterConsole;

internal static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        int exit = 1;
        app.Startup += async (_, _) =>
        {
            try
            {
                await Test(args);
                exit = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(); }
        };
        app.Run();
        return exit;
    }

    static async Task Test(string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var dir = Directory.CreateTempSubdirectory("lpc-test-");
        try
        {
            byte[] expected = Convert.FromHexString("021B41E4B8ADE381820D0A03");
            string source = "<STX><ESC>A中あ<CR><LF><ETX>";
            Check(CommandData.Encode(source,true).SequenceEqual(expected), "UTF8 + control codes");
            Check(CommandData.Encode(@"\<ESC>\\<ESC>",true).SequenceEqual("<ESC>\\\x1b"u8.ToArray()), "escaping");
            Check(CommandData.Encode("A<ESC>\r\nB\n",false).SequenceEqual("A<ESC>\r\nB\n"u8.ToArray()), "literal ZPL");
            var vm = new ConsoleViewModel(false);
            Check(vm.Items.Length >= 23 && vm.Items.All(p => p.Code.StartsWith("^XA") || p.Code == "~WC"),"ZPL presets");
            const string pallet = "日文生产示例";
            var zplItems = vm.Items;
            string zpl = vm.Items.Single(p => p.Name == pallet).Code;
            vm.Source = source;
            vm.Protocol = 1;
            Check(vm.Dirty && vm.Source == source && vm.Bytes.SequenceEqual(expected),"switch without replacing");
            Check(vm.Items.Length >= 18 && vm.Items.All(p => p.Code.StartsWith("<ESC>A") && p.Code.EndsWith("<ESC>Z")),"SBPL presets");
            string sbpl = vm.Items.Single(p => p.Name == pallet).Code;
            var switching = new ConsoleViewModel(false);
            var pairs = zplItems.Join(vm.Items, z => (z.Group,z.Name), s => (s.Group,s.Name), (z,s) => (z,s)).ToList();
            foreach (var (z,s) in pairs)
            {
                switching.UsePreset(z);
                switching.Protocol = 1;
                if (switching.Selected != s || switching.Hint != s.Hint || switching.Dirty ||
                    !switching.Bytes.SequenceEqual(CommandData.Encode(s.Code, true)))
                    throw new InvalidOperationException("SBPL switch failed: " + z.Name);
                switching.Protocol = 0;
                if (switching.Selected != z || switching.Source != z.Code || switching.Dirty ||
                    !switching.Bytes.SequenceEqual(CommandData.Encode(z.Code, false)))
                    throw new InvalidOperationException("ZPL switch failed: " + z.Name);
            }
            Check(pairs.Count > 0, $"bidirectional protocol switch for {pairs.Count} matching presets");
            foreach (var (name, pattern) in new[] { ("内置字体目录（Z:FNT）", "Z:*.FNT"),
                ("字体目录（E:TTF）", "E:*.TTF"), ("字体目录（E:FNT）", "E:*.FNT") })
                Check(zplItems.Single(p => p.Name == name).Code == $"^XA\n^WD{pattern}\n^XZ", name);
            switching.UsePreset(zplItems.Single(p => p.Name == "内置字体目录（Z:FNT）"));
            var unmatched = switching.Source;
            switching.Protocol = 1;
            Check(switching.Source == unmatched && switching.Hint.Contains("另一指令集"),"unmatched preset preserved");
            (string Name, int Width, int Height, string Id, bool Bar, bool Qr)[] samples =
            [
                ("英文库位示例", 400, 240, "A03B07", true, false),
                ("简中物料示例", 480, 320, "MT2048", false, true),
                ("繁中资产示例", 560, 320, "IT-0261", false, true),
                ("日文检验示例", 640, 400, "QC261216", true, false),
                ("中日外箱示例", 800, 560, "BX26121601", true, true)
            ];
            foreach (var catalog in new[] { zplItems, vm.Items })
            {
                var groups = catalog.GroupBy(p => p.Group).Last();
                Check(groups.Key == "完整标签" && groups.Select(p => p.Name)
                    .SequenceEqual(samples.Select(s => s.Name).Append(pallet)), "complete samples in last group");
            }
            foreach (var sample in samples)
            {
                var z = zplItems.Single(p => p.Name == sample.Name).Code;
                var s = vm.Items.Single(p => p.Name == sample.Name).Code;
                Check(z.Contains($"^PW{sample.Width}\n^LL{sample.Height}\n^CI28") &&
                    s.StartsWith($"<ESC>A<ESC>A1{sample.Height:D4}{sample.Width:D4}") &&
                    z.EndsWith("^XZ") && s.EndsWith("<ESC>Q1<ESC>Z") &&
                    z.Contains("^FD" + sample.Id + "^FS") && s.Contains(sample.Id + "<ESC>") &&
                    (!sample.Bar || (z.Contains("^BCN") && s.Contains(">H" + sample.Id + "<ESC>"))) &&
                    (!sample.Qr || (z.Contains("^FDMA," + sample.Id + "^FS") && s.Contains("DS2," + sample.Id + "<ESC>"))),
                    sample.Name + " size and payload");
            }
            string[] values = ["2026/12/15", "14:35:08", "L-02", "PO261215", "26121501",
                "48 C/S", "JP-10025-A", "耐熱樹脂ケース（ホワイト）"];
            Check(!zpl.Contains('#') && !sbpl.Contains('#') && values.All(v => zpl.Contains(v) && sbpl.Contains(v)),
                "pallet sample data in both protocols");
            Check(zpl.Contains("^BQN,2,7^FDQA,26121501^FS") && zpl.Contains("^FD26121501^FS") &&
                sbpl.Contains("2D30,Q,07,0,0<ESC>DS1,26121501<ESC>") &&
                sbpl.Contains("RG0,5,0,32,32,26121501<ESC>"), "pallet ID matches both QR codes");
            Check(zpl.Contains("^PW832") && zpl.Contains("^LL856") && sbpl.StartsWith("<ESC>A<ESC>A108560832")
                && zpl.Split("^GB").Length == 12 && sbpl.Split("<ESC>FW").Length == 12
                && sbpl.Split("<ESC>RG").Length == 18, "pallet dimensions, grid and text count");
            vm.ShowHex = true;
            Check(vm.Hex == "02 1B 41 E4 B8 AD E3 81 82 0D 0A 03","HEX");
            string file = Path.Combine(dir.FullName,"test.sbpl");
            var preview = new ConsoleViewModel(false) { Protocol = 1 };
            foreach (var preset in preview.Items)
            {
                preview.UsePreset(preset);
                string[] lines = preview.Source.Split('\n');
                var original = CommandData.Encode(preset.Code, true);
                if (preview.Dirty || !lines.All(line => line.StartsWith("<ESC>") && !line[5..].Contains("<ESC>"))
                    || !preview.Bytes.SequenceEqual(original))
                    throw new InvalidOperationException("SBPL format mismatch: " + preset.Name);
                preview.Source = preview.Source.Replace("\n", "\r\n");
                if (!preview.Bytes.SequenceEqual(original))
                    throw new InvalidOperationException("SBPL CRLF mismatch: " + preset.Name);
            }
            Console.WriteLine($"PASS {preview.Items.Length} SBPL presets, one ESC per line, unchanged bytes");
            preview.UsePreset(preview.Items.Single(p => p.Name == pallet));
            preview.Save(file);
            preview.Open(file);
            Check(CommandData.Read(file) == sbpl && preview.Source.Split('\n').Length == 92 &&
                preview.Bytes.SequenceEqual(CommandData.Encode(sbpl, true)), "pallet format save and reopen");
            preview.Source = "<ESC>A\n<ESC>Sabc\\<ESC><CR><LF>\n<ESC>Z";
            Check(preview.Bytes.SequenceEqual(CommandData.Encode(@"<ESC>A<ESC>Sabc\<ESC><CR><LF><ESC>Z", true)),
                "literal ESC and explicit line breaks");
            CommandData.Save(file, "<ESC>A\r\n<ESC>Z");
            preview.Open(file);
            Check(preview.Bytes.SequenceEqual(new byte[]{27,65,13,10,27,90}), "preserve existing file breaks");
            vm.Save(file);
            vm.Clear();
            vm.Open(file);
            Check(vm.Source==source && !vm.Dirty && vm.Bytes.SequenceEqual(expected) && File.ReadAllBytes(file)[0]==60, "save and reload");
            File.WriteAllBytes(file, [0xef,0xbb,0xbf,65,10,66,13,10]);
            Check(CommandData.Read(file)=="A\nB\r\n","BOM removed, line endings preserved");
            var pref = new Preferences(true,"测试","127.0.0.1","9100",true);
            pref.Save(file);
            Check(pref==Preferences.Read(file),"settings");
            await vm.RefreshAsync();
            Check(vm.Printers.Length > 0, $"Windows queues ({vm.Printers.Length})");
            int prompts = 0;
            bool enteredBusy = false;
            vm.PrinterSelectionRequired += _ => prompts++;
            vm.PropertyChanged += (sender, e) =>
            {
                if (e.PropertyName == nameof(vm.Busy) && sender is ConsoleViewModel { Busy: true })
                    enteredBusy = true;
            };
            foreach (var missing in new string?[] { null, "", "  " })
            {
                vm.Printer = missing;
                await vm.DispatchAsync();
            }
            Check(prompts == 3 && !enteredBusy && !vm.Logs[0].Error && vm.Logs[0].Message.Contains("选择本地"),
                "missing queue prompts before starting a job");
            vm.Printer = "LPC-Missing-" + Guid.NewGuid();
            await vm.DispatchAsync();
            Check(vm.Logs[0].Error && vm.Logs[0].Message.Contains("Windows"),"unknown queue");
            vm.Network = true;
            vm.Printer = null;
            vm.Address = "999.1.1.1";
            await vm.DispatchAsync();
            Check(vm.Logs[0].Error && vm.Logs[0].Message.Contains("IP"),"invalid address");
            vm.Address="127.0.0.1";
            vm.Port="65536";
            await vm.DispatchAsync();
            Check(vm.Logs[0].Error && vm.Logs[0].Message.Contains("端口"),"invalid port");
            using var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            vm.Port=((IPEndPoint)listener.LocalEndpoint).Port.ToString();
            async Task<byte[]> Receive(bool test)
            {
                var send = vm.DispatchAsync(test);
                using var remote = await listener.AcceptTcpClientAsync(token);
                using var output = new MemoryStream();
                await remote.GetStream().CopyToAsync(output,token);
                await send;
                return output.ToArray();
            }
            Check((await Receive(true)).Length==0 && !vm.Logs[0].Error,"TCP probe sends no bytes");
            byte[] actual = await Receive(false);
            Check(actual.SequenceEqual(expected) && !vm.Logs[0].Error,"TCP bytes = HEX");
            Check(prompts == 3, "TCP does not require a local printer");
            byte[] captured = [];
            RawTransport.WritePayload(0, vm.Bytes, (IntPtr handle, byte[] data, int count, out int written) =>
            {
                captured = data[..count];
                written = count;
                return true;
            });
            Check(captured.SequenceEqual(actual), "WritePrinter input = TCP bytes");
            int attempts = 0;
            try
            {
                RawTransport.WritePayload(0, vm.Bytes, (IntPtr handle, byte[] data, int count, out int written) =>
                {
                    attempts++;
                    written = count - 1;
                    return true;
                });
                throw new InvalidOperationException("short write not detected");
            }
            catch (IOException) { Check(attempts == 1,"short write no retry"); }
            using (var stalled = new TcpListener(IPAddress.Loopback,0))
            {
                stalled.Server.ReceiveBufferSize=1024;
                stalled.Start();
                vm.Port=((IPEndPoint)stalled.LocalEndpoint).Port.ToString();
                vm.Source=new string('x', 16*1024*1024);
                var writing=vm.DispatchAsync();
                using var peer=await stalled.AcceptTcpClientAsync(token);
                Check(vm.Busy && !vm.CanSend,"busy during blocked write");
                await vm.DispatchAsync();
                await writing;
                Check(!stalled.Pending() && vm.Ready && vm.Logs[0].Error && vm.Logs[0].Message.Contains("超时"),
                    "write timeout and duplicate suppression");
            }
            vm.Source=source;
            vm.Port=((IPEndPoint)listener.LocalEndpoint).Port.ToString();
            listener.Stop();
            await vm.DispatchAsync();
            Check(vm.Logs[0].Error && vm.Ready,"refused connection");
            vm = new ConsoleViewModel(false) { Printer = vm.Printers.Last() };
            string? restored = vm.Printer;
            var window = new MainWindow(vm) { ShowInTaskbar=false, ShowActivated=false, Opacity=0 };
            window.Show();
            while(vm.Refreshing) await Task.Delay(20,token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(window.Editor.Text == vm.Source && window.Queues.Items.Count > 0,"WPF bindings and queue list");
            Check((string?)window.Queues.SelectedItem == restored,"restored local queue");
            var query = vm.Items.Single(p => p.Code.Contains("^HWE:*.TTF"));
            vm.UsePreset(query);
            await vm.DispatchAsync();
            Check(vm.ShowReply && vm.ReplyStatus.Contains("未发送") && vm.SendLabel == "查询目录",
                "local queue blocks host queries");
            using var printer = new TcpListener(IPAddress.Loopback, 0);
            printer.Start();
            vm.Network = true;
            vm.Address = "127.0.0.1";
            vm.Port = ((IPEndPoint)printer.LocalEndpoint).Port.ToString();
            async Task SimulateReply(bool close, params string[] chunks)
            {
                var pending = vm.DispatchAsync();
                using var peer = await printer.AcceptTcpClientAsync(token);
                var stream = peer.GetStream();
                byte[] request = new byte[vm.Bytes.Length];
                await stream.ReadExactlyAsync(request, token);
                Check(request.SequenceEqual(vm.Bytes), "directory request = HEX");
                foreach (string chunk in chunks)
                {
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(chunk), token);
                    await Task.Delay(25,token);
                }
                if (close) peer.Client.Shutdown(SocketShutdown.Send);
                await pending.WaitAsync(token);
            }
            await SimulateReply(false, "\u0002\r\nDIR E:*.TTF\r\n* E:NOTO", "JP.TTF  123456\r\n-102400 bytes free\r\n", "\u0003");
            await Render(window,"directory",args);
            Check(vm.Reply.Contains("NOTOJP.TTF") && vm.Reply.EndsWith("bytes free") && !vm.Logs[0].Error &&
                window.ReplyBox.IsVisible && window.ReplyBox.Text == vm.Reply, "segmented reply ends at ETX on live connection");
            vm.Source = "^XA^HWZ:*.FNT^HWE:*.TTF^XZ";
            await SimulateReply(false,"\u0002DIR Z:\u0003\u0002DIR E:\u0003");
            Check(vm.Reply == "DIR Z:\nDIR E:" && !vm.Logs[0].Error,"two directory frames");
            vm.UsePreset(query);
            await SimulateReply(true, "\u0002DIR E:*.TTF");
            Check(vm.Reply == "DIR E:*.TTF" && vm.Logs[0].Error && vm.ReplyStatus.Contains("不完整"),"truncated response");
            await SimulateReply(false);
            Check(vm.Reply.Length == 0 && vm.Logs[0].Error && vm.ReplyStatus.Contains("超时"), "no stale data after timeout");
            vm.UsePreset(vm.Items.First());
            await vm.DispatchAsync(true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(window.LogScroll.IsVisible && !vm.ShowReply && vm.SendLabel == "发送指令", "normal send restores log view");
            vm.Network = false;
            vm.Open(file);
            vm.Source = "A\nB\r\nC";
            window.Editor.CaretIndex = window.Editor.Text.Length;
            window.Editor.SelectedText="!";
            Check(vm.Source=="A\nB\r\nC!","WPF editor mixed newlines");
            vm.UsePreset(vm.Items.First(p=>p.Name=="中英日混合"));
            await Render(window,"zpl",args);
            var radio = Children<RadioButton>(window).Single(r=>Equals(r.Content,"TCP/IP"));
            radio.IsChecked=true;
            radio.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            var protocol = Children<ComboBox>(window).Single(c=>c!=window.Queues);
            protocol.SelectedIndex=1;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(vm.Sbpl && vm.Network && vm.Selected?.Name == "中英日混合" &&
                window.Editor.Text.StartsWith("<ESC>A\n<ESC>V"),"dropdown switches editor to SBPL");
            vm.UsePreset(vm.Items.Single(p=>p.Name==pallet));
            protocol.SelectedIndex=0;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var selectedButton = Children<Button>(window).Single(b=>Equals(b.Content,pallet));
            Check(vm.Selected == selectedButton.DataContext as Preset && window.Editor.Text == zpl &&
                selectedButton.FontWeight == FontWeights.DemiBold && selectedButton.TranslatePoint(new Point(),window).Y < window.ActualHeight,
                "dropdown switches full label, highlights and reveals the matching preset");
            protocol.SelectedIndex=1;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(window.Editor.Text == CommandData.FormatSbpl(sbpl) && !window.Editor.CanUndo,
                "dropdown restores formatted SBPL and clears previous undo history");
            var tokenButton = Children<Button>(window).Single(b=>Equals(b.Content,"<ESC>"));
            window.Editor.SelectAll();
            tokenButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(vm.Bytes.SequenceEqual(new byte[] { 27 }) && vm.Dirty,"insert ESC button");
            vm.Clear();
            var mixed = Children<Button>(window).Single(b=>Equals(b.Content,"中英日混合"));
            mixed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.Editor.Text.StartsWith("<ESC>A\n<ESC>V") && !vm.Dirty,"load formatted preset button");
            await Render(window,"sbpl",args);
            vm.ShowHex=true;
            window.Width=880;
            window.Height=600;
            await Render(window,"hex",args);
            Check(!window.Editor.IsVisible && vm.Hex.StartsWith("1B 41"),"WPF SBPL and HEX");
        }
        finally { dir.Delete(true); }
    }

    static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T match) yield return match;
            foreach(var descendant in Children<T>(child)) yield return descendant;
        }
    }

    static async Task Render(MainWindow window, string name, string[] args)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if(!args.Contains("--images")) return;
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(AppContext.BaseDirectory,name+".png"));
        encoder.Save(file);
    }
}
