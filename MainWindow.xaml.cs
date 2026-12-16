using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;

namespace LabelPrinterConsole;

public sealed class PresetMatch : IMultiValueConverter
{
    public object Convert(object[] values, Type type, object parameter, CultureInfo culture) =>
        values[0] is Preset preset && preset.Equals(values[1]);

    public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class MainWindow : Window
{
    private readonly ConsoleViewModel vm;
    private const string Filters = "ZPL 指令|*.zpl|SBPL 指令|*.sbpl|文本文件|*.txt";

    private readonly bool persist;
    public MainWindow() : this(new ConsoleViewModel()) { persist = true; }

    internal MainWindow(ConsoleViewModel model)
    {
        InitializeComponent();
        vm = model;
        DataContext = vm;
        vm.PrinterSelectionRequired += message =>
        {
            MessageBox.Show(this, message, "请选择打印机", MessageBoxButton.OK, MessageBoxImage.Information);
            Queues.Focus();
        };
        Tokens.ItemsSource = new[] { "<ESC>", "<STX>", "<ETX>", "<CR>", "<LF>" };
        vm.Logs.CollectionChanged += (_, _) => LogScroll.ScrollToTop();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Busy)) SendLabel.Text = vm.Busy ? "处理中…" : "发送指令";
            if (e.PropertyName == nameof(vm.Selected)) ResetEditor();
        };
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
    }

    private async void WindowLoaded(object sender, RoutedEventArgs e) => await vm.RefreshAsync();
    private async void Refresh(object sender, RoutedEventArgs e) => await vm.RefreshAsync();
    private void SelectLocal(object sender, RoutedEventArgs e) => vm.Network = false;
    private void SelectNetwork(object sender, RoutedEventArgs e) => vm.Network = true;
    private async void Send(object sender, RoutedEventArgs e) => await vm.DispatchAsync();
    private async void TestConnection(object sender, RoutedEventArgs e) => await vm.DispatchAsync(true);
    private void ClearLogs(object sender, RoutedEventArgs e) => vm.Logs.Clear();
    private void Reload(object sender, RoutedEventArgs e)
    {
        vm.LoadPresets();
        if (vm.Items.Length > 0) vm.Log($"已重载 {vm.Items.Length} 个 {vm.Language} 预设。");
    }

    private void PresetLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Preset preset } button && preset == vm.Selected)
            button.BringIntoView();
    }

    private void LoadPreset(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Preset preset } && ConfirmReplace())
            vm.UsePreset(preset);
        Editor.Focus();
    }

    private void ClearEditor(object sender, RoutedEventArgs e)
    {
        if (!ConfirmReplace()) return;
        vm.Clear();
        Editor.Focus();
    }

    private void ResetEditor()
    {
        Editor.IsUndoEnabled = false;
        Editor.IsUndoEnabled = true;
        Editor.CaretIndex = 0;
        Editor.ScrollToHome();
    }

    private void InsertToken(object sender, RoutedEventArgs e)
    {
        vm.ShowHex = false;
        Editor.Focus();
        string token = (string)((Button)sender).Content;
        int start = Editor.SelectionStart;
        Editor.SelectedText = token;
        Editor.Select(start + token.Length, 0);
    }

    private bool ConfirmReplace()
    {
        if (!vm.Dirty) return true;
        return MessageBox.Show(this, "当前指令已修改，是否先保存？", "未保存的指令",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) switch
        {
            MessageBoxResult.Yes => Save(false),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private void OpenFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "指令文件|*.zpl;*.sbpl;*.txt|" + Filters };
        if (dialog.ShowDialog(this) != true || !ConfirmReplace()) return;
        try
        {
            vm.Open(dialog.FileName);
            Editor.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { vm.Log("打开失败。" + ex.Message, true); }
    }

    private void SaveFile(object sender, RoutedEventArgs e) => Save(false);
    private void SaveAs(object sender, RoutedEventArgs e) => Save(true);

    private bool Save(bool saveAs)
    {
        var path = vm.FilePath;
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = Filters, FilterIndex = vm.Sbpl ? 2 : 1,
                FileName = Path.GetFileNameWithoutExtension(path) ?? vm.Selected?.Name ?? "打印测试"
            };
            if (dialog.ShowDialog(this) != true) return false;
            path = dialog.FileName;
        }
        try { vm.Save(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { vm.Log("保存失败。" + ex.Message, true); return false; }
    }

    private async void Shortcut(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Enter or Key.S or Key.O)) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (e.Key == Key.Enter) await vm.DispatchAsync();
        else if (e.Key == Key.O) OpenFile(sender, e);
        else Save(false);
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (!persist) return;
        if (vm.Busy)
        {
            vm.Log("正在处理请求，请等待操作结束再关闭窗口。", true);
            e.Cancel = true;
            return;
        }
        if (!ConfirmReplace()) { e.Cancel = true; return; }
        try
        {
            new Preferences(vm.Network, vm.Printer, vm.Address, vm.Port, vm.Sbpl).Save(Preferences.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, ex.Message, "无法保存连接设置", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
