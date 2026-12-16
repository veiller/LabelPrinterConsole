# 标签机调试工具

解压整个 Windows x64 发布包，保留程序旁的 `Presets` 目录，运行 `LabelPrinterConsole.exe`。精简版需要电脑已安装 .NET 10 Desktop Runtime（Windows x64）。分发时可省略调试符号文件 `.pdb`。

## 现场首次测试

1. 确认标签纸尺寸、打印机当前语言和目标端口。选择 Windows 队列，或填写 IP 和端口（默认 9100）。「测试连接」只建立并关闭 TCP 连接。
2. 斑马 ZPL 和佐藤 SZPL 模式选 **ZPL / SZPL**，佐藤原生模式选 **SBPL**。切换时，未修改的预设会自动加载另一指令集中同组同名的版本。已修改的指令、文件和没有对应预设的内容会保留原文，请在发送前核对指令及 HEX。工具不会切换设备模式。
3. 点选「英文测试」，核对目标再按 **Ctrl+Enter** 发送。若不出纸，检查设备面板、纸张、语言模式和 Windows 队列中的挂起作业。
4. 依次试「中英日混合」、单语言、字体对照。坐标和字号以点为单位，203 dpi 每毫米约 8 点，300 dpi 每毫米约 12 点。窄标签可先减小字号或缩短文本。
5. 「查看 HEX」显示本次发送的数据。字节数为指令总长，报错时可能已传输一部分。提交队列或写入 TCP 后仍需看实物。超时或失败后请先检查队列及出纸情况，程序不会自动重发。

只发送已检查的指令。自定义命令可以更改设备设置或打印多份。目录类指令可能输出多张标签。

## 通过 TCP/IP 查询 ZPL 目录

选择 **TCP/IP** 和 **ZPL / SZPL**，填写设备 IP 和端口。在「目录查询（TCP/IP）」中选择预设，点击「查询目录」或按 Ctrl+Enter。也可以在编辑器中直接输入 `^XA^HWE:*.TTF^XZ`。查询通过同一条 TCP 连接接收结果，单独发送这些预设不会打印标签。

| 查询指令 | 返回内容 |
| --- | --- |
| `^HWZ:*.FNT` | 内置 FNT 字体 |
| `^HWE:*.TTF`、`^HWE:*.FNT` | E: 中的 TTF 或 FNT 字体 |
| `^HWE:*.*`、`^HWR:*.*` | E: 或 R: 中的全部对象 |

底部「设备回包」显示最近一次查询的地址、状态、接收字节数和目录正文。可拖动分隔条放大区域，点击正文后按 Ctrl+A、Ctrl+C 复制。返回的字体路径可填入「指定字体」示例。

工具按大写 `^HW` 的数量等待相应的 STX / ETX 回包，最多等 5 秒、接收 1 MiB。超时或连接提前断开会提示并保留已收到的文本。请检查打印机和端口是否支持双向通信，SZPL 模式还需确认固件支持。Windows 本地 RAW 队列无法在本工具中回读，查询会在发送前拦截。如需纸质清单，可使用「字体调试」中的 `^WD` 预设。

## 完整标签示例

预设列表末尾的「完整标签」在两种指令集下使用同一组示例数据。以下宽 × 高按 203 dpi（8 点/mm）计算。发送前请确认纸张大小，换用其他分辨率时需相应调整坐标和尺寸。

| 示例 | 参考尺寸 | 测试重点 | 预期扫码结果 |
| --- | --- | --- | --- |
| 英文库位 | 50 × 30 mm | 窄纸、库位大字、Code 128 | A03B07 |
| 简中物料 | 60 × 40 mm | 批次、数量、二维码 | MT2048 |
| 繁中资产 | 70 × 40 mm | 繁体字、资产编号、二维码 | IT-0261 |
| 日文检验 | 80 × 50 mm | 假名、判定栏、Code 128 | QC261216 |
| 中日外箱 | 100 × 70 mm | 中日文字、Code 128 与二维码同值 | BX26121601 |
| 日文生产 | 104 × 107 mm | 生产日期、托盘编号、表格及二维码 | 26121501 |

## 中文或日文出现空白、方框或乱码

- **ZPL / SZPL** 用 `^CI28` 选 UTF-8。用「内置字体目录（Z:FNT）」查看内置字体，用「字体目录（E:TTF）」和「字体目录（E:FNT）」分别检查 E: 中的两种字体文件。三个预设均只打印清单，不会下载或修改字体。要查看临时存储区，可将 E: 改为 R:。在「指定字体」里把每个 `E:CJK.TTF` 替换成设备上真实存在的字体路径。SZPL 和旧固件对字体、目录及编码命令的兼容性可能不同。
- **SBPL** 多语言示例依据 SATO CL4NX Programming Reference 第 8.21、8.22 节。示例 `<ESC>RG0,5,0,30,30,日本語` 表示 UTF-8、日文字体、常规样式、宽高各 30 点。简中、繁中、日文分别用字体集 6、4、5。RH 示例中的 `sample.ttf` 需换成打印机里的字体。机型或固件不支持 RG / RH 时，先查设备手册并试 S、M 内置字体。本工具未提供未经确认的 SBPL 字体目录或配置命令。
- 「中」的 UTF-8 为 `E4 B8 AD`，「あ」为 `E3 81 82`。若字节正确但字形缺失，检查字库覆盖范围及设备字符集。Windows 安装的字体不会随指令发送。

## 编辑和扩展

SBPL 预设和在 SBPL 模式下打开的单行 `.sbpl` 文件以 `<ESC>` 开头时，编辑器会按指令分行显示。保存和发送时自动去掉每个 `<ESC>` 前的一次排版换行。需要发送真实换行时，请插入 `<CR>` 或 `<LF>`。原本就有换行的文件保持原样。

**Ctrl+O** 打开 UTF-8 的 .zpl、.sbpl、.txt 文件，**Ctrl+S** 保存编辑原文，另存为可保留原文件。打开时去掉 UTF-8 文件头，保存和发送时不加 BOM，不补换行或结束符。编辑器软换行不会产生字节。

SBPL 中 `<ESC>`、`<STX>`、`<ETX>`、`<CR>`、`<LF>` 对应 1B、02、03、0D、0A。写 `\<ESC>` 发送字面量 `<ESC>`，写 `\\<ESC>` 发送一个反斜杠和一个 1B。ZPL 原样发送上述文字。

修改程序旁的 `Presets/ZPL.json` 或 `Presets/SBPL.json` 后点击「重载」。复制一项，填写 Group 分组、Name 名称、Hint 说明和 Code 指令。JSON 中换行写成 `\n`，反斜杠写成 `\\`。更新程序前请备份自定义预设。正常退出时连接和指令集设置保存在 `%LOCALAPPDATA%\LabelPrinterConsole\settings.json`。

## 验证记录

本机已核对 UTF-8、控制符、HEX、TCP 回环、WritePrinter 调用参数、异常与超时处理、队列枚举、设置和文件读写、WPF 窗口交互。虚拟 PDF 队列的 RAW 测试在打印处理阶段返回 Windows 错误 87。实际设备打印需现场核对。

| 设备模式 | 型号 / 固件 / DPI | 英文 | 简繁中文 | 日文 | 字体与位置 |
| --- | --- | --- | --- | --- | --- |
| ZPL | 待记录 | 待测 | 待测 | 待测 | 待测 |
| SZPL | 待记录 | 待测 | 待测 | 待测 | 待测 |
| SBPL | 待记录 | 待测 | 待测 | 待测 | 待测 |

## 从源码构建

在 Windows 使用 .NET 10 或更新的 SDK。测试使用回环端口和本机队列枚举，需 Windows 打印服务运行且至少安装一个队列，不向现有打印机发送作业。

```powershell
dotnet build LabelPrinterConsole.slnx -c Release
dotnet run --project Tests/LabelPrinterConsole.Tests.csproj -c Release
dotnet publish LabelPrinterConsole.csproj -c Release -r win-x64 -p:PublishProfile=FolderProfile
```

## 参考

- [Zebra ^CI 字符集](https://docs.zebra.com/us/en/printers/software/zpl-pg/c-zpl-zpl-commands/r-zpl-ci.html)
- [Zebra ^WD 目录打印](https://docs.zebra.com/us/en/printers/software/zpl-pg/c-zpl-zpl-commands/r-zpl-wd.html)
- [Zebra ^HW 目录回传](https://docs.zebra.com/us/en/printers/software/zpl-pg/c-zpl-zpl-commands/r-zpl-hw.html)
- [SATO CL4NX 编程参考手册副本](https://github.com/trehoffman/SATO_Label_Generator_Service/blob/HEAD/docs/CL4NX%20Programming%20Reference.pdf)
- [SATO CL4NX 可用字体](https://www.manual.sato-global.com/printer/cl4nx_cl6nx/main/main_GUID-2E2F564E-03A7-41B2-A294-56681592A065.html)
