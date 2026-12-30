using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using static CFRezManager.LocalizedText;
using MessageBox = System.Windows.MessageBox;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using DataFormats = System.Windows.DataFormats;

namespace CFRezManager;

internal partial class ConverterWindow : Window
{
    private sealed record Row(ConversionSource Source, FormatConversion? Format, string Status,
        string? Detail = null, bool Failed = false);
    private readonly ObservableCollection<Row> rows = [];
    private CancellationTokenSource? active;

    public ConverterWindow(ConversionSource[]? sources = null, string[]? paths = null)
    {
        InitializeComponent();
        Title = Pick("格式转换", "File converter") + " · CF Rez Manager";
        FilesButton.Content = Pick("添加文件", "Add files");
        FolderButton.Content = Pick("添加文件夹", "Add folder");
        RemoveButton.Content = Pick("移除选中", "Remove selected");
        ClearButton.Content = Pick("清空", "Clear");
        FormatLabel.Text = Pick("转换方式", "Conversion");
        StorageLabel.Text = Pick("LTC 输出", "LTC output");
        KeepFolders.Content = Pick("保留子目录", "Keep subfolders");
        SourceLabel.Text = Pick("文件", "File");
        TargetLabel.Text = Pick("格式", "Format");
        ResultLabel.Text = Pick("结果", "Result");
        DropLabel.Text = Pick("拖入文件或文件夹", "Drop files or folders here");
        OutputLabel.Text = Pick("输出目录", "Output folder");
        BrowseButton.Content = Pick("浏览…", "Browse…");
        OpenButton.Content = Pick("打开目录", "Open folder");
        Queue.ItemsSource = rows;
        Mode.Items.Add(Pick("自动匹配", "Automatic"));
        foreach (var format in FormatConversion.Formats) Mode.Items.Add(format);
        Storage.ItemsSource = new[] { Pick("自动", "Automatic"), "CrossFire", "LithTech" };
        Storage.SelectedIndex = Mode.SelectedIndex = 0;
        Output.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CFRez-Converted");
        AddSources(sources ?? []);
        if (sources is { Length: 0 }) Status.Text = Pick("未找到支持的文件", "No supported files found");
        if (paths is { Length: > 0 }) Loaded += async (_, _) => await AddPaths(paths);
    }

    private Row Prepare(ConversionSource source)
    {
        var format = Mode.SelectedItem as FormatConversion ??
                     FormatConversion.Formats.First(f => f.From == source.Extension);
        return format.From == source.Extension
            ? new(source, format, Pick("等待", "Pending"))
            : new(source, null, Pick("跳过", "Skipped"));
    }

    private void OnModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Mode.SelectedIndex < 0 || Storage.SelectedIndex < 0) return;
        for (int i = 0; i < rows.Count; i++) rows[i] = Prepare(rows[i].Source);
        UpdateQueue();
    }

    private void UpdateQueue()
    {
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int count = rows.Count(row => row.Format is not null);
        Status.Text = Pick($"待转换 {count} / {rows.Count}", $"Queued {count} / {rows.Count}");
        Progress.Value = 0;
        Progress.Maximum = Math.Max(count, 1);
        RunButton.IsEnabled = count > 0;
        RunButton.Content = Pick("开始转换", "Convert");
        RemoveButton.IsEnabled = ClearButton.IsEnabled = rows.Count > 0;
        Storage.IsEnabled = Mode.SelectedItem is not FormatConversion mode || mode.To == "ltc";
    }

    private void AddSources(IEnumerable<ConversionSource> sources)
    {
        var seen = rows.Select(r => r.Source.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
            if (seen.Add(source.Id)) rows.Add(Prepare(source));
        UpdateQueue();
    }

    private void RemoveSelected(object sender, RoutedEventArgs e)
    {
        foreach (var row in Queue.SelectedItems.Cast<Row>().ToArray()) rows.Remove(row);
        UpdateQueue();
    }

    private void ClearAll(object sender, RoutedEventArgs e)
    {
        rows.Clear();
        UpdateQueue();
    }

    private async void AddFiles(object sender, RoutedEventArgs e)
    {
        var extensions = FormatConversion.Formats.Select(f => "*." + f.From).Distinct();
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = Pick("支持的文件", "Supported files") + "|" + string.Join(';', extensions)
        };
        if (dialog.ShowDialog(this) == true) await AddPaths(dialog.FileNames);
    }

    private async void AddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Multiselect = true };
        if (dialog.ShowDialog(this) == true) await AddPaths(dialog.FolderNames);
    }

    private void OnDrag(object sender, DragEventArgs e)
    {
        e.Effects = active is null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (active is null && e.Data.GetData(DataFormats.FileDrop) is string[] paths) await AddPaths(paths);
    }

    private async Task AddPaths(string[] paths)
    {
        using var cts = new CancellationTokenSource();
        SetBusy(cts);
        Status.Text = Pick("扫描文件…", "Scanning…");
        Progress.IsIndeterminate = true;
        try
        {
            var sources = await Task.Run(() => ConversionSource.FromPaths(paths, cts.Token).ToArray());
            AddSources(sources);
            if (sources.Length == 0) Status.Text = Pick("未找到支持的文件", "No supported files found");
        }
        catch (OperationCanceledException) { UpdateQueue(); }
        catch (Exception ex) { UpdateQueue(); ShowError(ex); }
        finally { Progress.IsIndeterminate = false; SetBusy(null); }
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (Directory.Exists(Output.Text)) dialog.InitialDirectory = Output.Text;
        if (dialog.ShowDialog(this) == true) Output.Text = dialog.FolderName;
    }

    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = Path.GetFullPath(Output.Text.Trim());
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private void SetBusy(CancellationTokenSource? cts)
    {
        active = cts;
        Inputs.IsEnabled = Options.IsEnabled = Destination.IsEnabled = cts is null;
        RunButton.IsEnabled = cts is not null || rows.Any(r => r.Format is not null);
        RunButton.Content = cts is null ? Pick("开始转换", "Convert") : Pick("取消", "Cancel");
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (active is null) return;
        e.Cancel = true;
        active.Cancel();
        Status.Text = Pick("正在停止…", "Stopping…");
    }

    private async void Run(object sender, RoutedEventArgs e)
    {
        if (active is not null)
        {
            active.Cancel();
            Status.Text = Pick("正在停止…", "Stopping…");
            return;
        }
        string folder;
        try
        {
            folder = Path.GetFullPath(Output.Text.Trim());
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) { ShowError(ex); return; }

        using var cts = new CancellationTokenSource();
        SetBusy(cts);
        int success = 0, failed = 0;
        Progress.Value = 0;
        bool keep = KeepFolders.IsChecked == true;
        var storage = (LtcStorage)Storage.SelectedIndex;
        try
        {
            for (int i = 0; i < rows.Count; i++) rows[i] = Prepare(rows[i].Source);
            for (int i = 0; i < rows.Count && !cts.IsCancellationRequested; i++)
            {
                var row = rows[i];
                if (row.Format is null) continue;
                Status.Text = $"{success + failed + 1} / {Progress.Maximum}   {row.Source.RelativePath}";
                rows[i] = row with { Status = Pick("转换中…", "Converting…") };
                try
                {
                    string path = await Task.Run(() => row.Format.Run(row.Source, folder, storage, keep));
                    rows[i] = row with { Status = "✓  " + Path.GetRelativePath(folder, path), Detail = path };
                    success++;
                }
                catch (Exception ex)
                {
                    rows[i] = row with { Failed = true, Status = ex.Message, Detail = ex.Message };
                    failed++;
                }
                Progress.Value = success + failed;
            }
            Status.Text = (cts.IsCancellationRequested ? Pick("已取消  ·  ", "Cancelled  ·  ") : "") +
                Pick($"成功 {success}  ·  失败 {failed}", $"Converted {success}  ·  Failed {failed}");
        }
        finally { SetBusy(null); }
    }
}
