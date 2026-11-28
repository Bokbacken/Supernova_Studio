using System.IO;
using System.Windows;
using Microsoft.Win32;
using SupernovaStudio.Core.Convert;
using SupernovaStudio.Core.Fat;

namespace SupernovaStudio.App;

public sealed class FolderChoice
{
    public bool IsChecked { get; set; } = true;
    public string Text { get; init; } = "";
    public required PlanItem Item { get; init; }
}

public partial class MainWindow : Window
{
    private ConversionRunner? _runner;
    private IReadOnlyList<PlanItem>? _items;
    private ConvertOptions _options = new();
    private CancellationTokenSource? _cts;

    public MainWindow()
    {
        InitializeComponent();
        Editor.FfmpegDirProvider = () => FfmpegBox.Text.Trim();
    }

    private static void Browse(System.Windows.Controls.TextBox box)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog() == true) box.Text = dlg.FolderName;
    }

    private void BrowseSource(object s, RoutedEventArgs e) => Browse(SourceBox);
    private void BrowseDest(object s, RoutedEventArgs e) => Browse(DestBox);
    private void BrowseFfmpeg(object s, RoutedEventArgs e) => Browse(FfmpegBox);

    private void Log(string line, bool error = false) =>
        AppendLog(error ? "! " + line : line);
    private void AppendLog(string line)
    {
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private void SetBusy(bool busy)
    {
        AnalyzeBtn.IsEnabled = !busy;
        StartBtn.IsEnabled = !busy && _items is { Count: > 0 };
        CancelBtn.IsEnabled = busy;
    }

    private async void Analyze(object s, RoutedEventArgs e)
    {
        string src = SourceBox.Text.Trim(), dest = DestBox.Text.Trim();
        if (src.Length == 0 || dest.Length == 0) { MessageBox.Show("Välj källa och mål först."); return; }
        var ff = FfmpegLocator.Find(FfmpegBox.Text.Trim());
        if (ff is null) { MessageBox.Show("Hittar inte ffmpeg/ffprobe. Ange mapp eller lägg dem i PATH."); return; }

        _options = new ConvertOptions
        {
            AviAspect = (AviAspectMode)AviAspectBox.SelectedIndex,
            WebAspect = (WebAspectMode)WebAspectBox.SelectedIndex,
            WebMp4 = WebBox.IsChecked == true,
            Mp4Only = Mp4OnlyBox.IsChecked == true || RepairBox.IsChecked == true,
            RepairUpscaled = RepairBox.IsChecked == true,
            NoUpscale = NoUpscaleBox.IsChecked == true || RepairBox.IsChecked == true,
            HwDecode = HwBox.IsChecked == true,
            Mp4Qsv = QsvBox.IsChecked == true,
            Force = ForceBox.IsChecked == true,
        };
        var mode = NameModeBox.SelectedIndex == 1 ? FatNameMode.Unicode : FatNameMode.Ascii;

        _items = null;
        _runner = new ConversionRunner(ff.Value.Ffmpeg, ff.Value.Ffprobe);
        LogBox.Clear();
        _cts = new CancellationTokenSource();
        SetBusy(true);
        StatusText.Text = "Analyserar…";
        try
        {
            _items = await _runner.PrepareAsync(src, dest, _options, mode, _cts.Token, KeepRootBox.IsChecked == true);
            FolderList.ItemsSource = _items.Where(i => i.Error is null && (i.Jobs.Jobs.Count > 0 || i.Plan.Copies.Count > 0))
                .Select(i => new FolderChoice { Item = i, Text = $"{Path.GetFileName(i.Plan.SourceFolder)}  ->  {i.Plan.OutDir}" }).ToList();
            int jobs = 0;
            foreach (var it in _items)
            {
                Log($"{it.Plan.SourceFolder}  ->  {it.Plan.OutDir}");
                if (it.Error is not null) { Log($"   {it.Error}", true); continue; }
                foreach (var j in it.Jobs.Jobs) { Log($"   {j.Kind}: {j.Description}"); jobs++; }
                foreach (var k in it.Jobs.Skipped) Log($"   hoppar över {k.Kind} ({k.Reason})");
                foreach (var c in it.Plan.Copies.Where(c => Path.GetFileName(c.Source) != Path.GetFileName(c.Destination)))
                    Log($"   namn: {Path.GetFileName(c.Source)} -> {Path.GetFileName(c.Destination)}");
            }
            StatusText.Text = $"{_items.Count} mappar, {jobs} konverteringar planerade";
        }
        catch (OperationCanceledException) { StatusText.Text = "Avbruten"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Log(ex.Message, true); StatusText.Text = "Fel"; }
        finally { SetBusy(false); }
    }

    private async void Start(object s, RoutedEventArgs e)
    {
        if (_runner is null || _items is null) return;
        _cts = new CancellationTokenSource();
        SetBusy(true);
        Bar.Value = 0;
        var failures = new List<string>();
        int ok = 0;
        var progress = new Progress<RunProgress>(p =>
        {
            if (p.IsError) failures.Add(p.Message); else if (p.Message.StartsWith("OK ")) ok++;
            Bar.Maximum = Math.Max(1, p.Total);
            Bar.Value = p.Done;
            StatusText.Text = $"{p.Done}/{p.Total}";
            Log(p.Message, p.IsError);
        });
        try
        {
            var chosen = (FolderList.ItemsSource as IEnumerable<FolderChoice> ?? []).Where(c => c.IsChecked).Select(c => c.Item).ToList();
            if (chosen.Count == 0) { StatusText.Text = "Inga mappar valda"; return; }
            await _runner.RunAsync(chosen, _options, progress, _cts.Token);
            Log($"--- Sammanfattning: {ok} lyckades, {failures.Count} fel ---");
            foreach (string f in failures) Log(f, true);
            StatusText.Text = failures.Count == 0 ? "Klart" : $"Klart med {failures.Count} fel (se loggen)";
        }
        catch (OperationCanceledException) { StatusText.Text = "Avbruten"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Log(ex.Message, true); StatusText.Text = "Fel"; }
        finally { SetBusy(false); }
    }

    private void SetAll(bool v)
    {
        foreach (var c in FolderList.ItemsSource as IEnumerable<FolderChoice> ?? []) c.IsChecked = v;
        FolderList.Items.Refresh();
    }

    private void SelectAll(object s, RoutedEventArgs e) => SetAll(true);
    private void SelectNone(object s, RoutedEventArgs e) => SetAll(false);

    private void Cancel(object s, RoutedEventArgs e) => _cts?.Cancel();
}
