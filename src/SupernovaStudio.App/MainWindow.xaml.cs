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
    public string Rel { get; init; } = "";
    public string Group1 => Rel.Contains('\\') ? Rel.Substring(0, Rel.IndexOf('\\')) : "(rot)";
    public string Artist => Item.Meta?.Artist ?? "";
    public string Title => Item.Meta?.Title ?? "";
    public string Genre => string.IsNullOrWhiteSpace(Item.Meta?.Genre) ? "(saknas)" : Item.Meta!.Genre;
    public string Year => string.IsNullOrWhiteSpace(Item.Meta?.Year) ? "(saknas)" : Item.Meta!.Year;
    public string Language => string.IsNullOrWhiteSpace(Item.Meta?.Language) ? "(saknas)" : Item.Meta!.Language;
    public string Edition => string.IsNullOrWhiteSpace(Item.Meta?.Edition) ? "(saknas)" : Item.Meta!.Edition;
    public string FirstLetter => (Artist.Length > 0 ? char.ToUpperInvariant(Artist[0]).ToString() : "?");
    public string TitleLetter => (Title.Length > 0 ? char.ToUpperInvariant(Title[0]).ToString() : "?");
    public string Sortname => System.IO.Path.GetFileName(Item.Plan.SourceFolder);
    public bool Matches(string f) => f.Length == 0 || $"{Artist} {Title} {Genre} {Year} {Language} {Edition} {Rel}".Contains(f, StringComparison.CurrentCultureIgnoreCase);
}

public partial class MainWindow : Window
{
    private ConversionRunner? _runner;
    private IReadOnlyList<PlanItem>? _items;
    private ConvertOptions _options = new();
    private CancellationTokenSource? _cts;
    private ConvertSettingsWindow _settings = null!;
    private List<FolderChoice> _choices = new();
    private System.Windows.Data.ListCollectionView? _view;

    public MainWindow()
    {
        InitializeComponent();
        Editor.FfmpegDirProvider = () => _settings.FfmpegDir;
        LoadSettings();
        _settings = new ConvertSettingsWindow();
        RefreshSummary();
        UpdateService.BeforeRestart = () => { if (_running) SaveSession(); };
        Loaded += async (_, _) =>
        {
            await TryRestoreSessionAsync();
            string r = await UpdateService.CheckAsync(this, silent: true);
            if (!r.StartsWith("Du har") && !r.StartsWith("Uppdatering fungerar")) AppendLog(r);
        };
        Closing += (_, _) => { if (_running) { SaveSession(); _cts?.Cancel(); } SaveSettings(); _settings.AllowClose = true; _settings.Owner = null; _settings.Close(); };
    }

    private static async Task<bool> DirExistsAsync(string path, int ms = 1500)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var t = Task.Run(() => Directory.Exists(path));
            return await Task.WhenAny(t, Task.Delay(ms)) == t && await t;
        }
        catch { return false; }
    }

    private static async void Browse(System.Windows.Controls.ComboBox box)
    {
        try
        {
            bool ok = await DirExistsAsync(box.Text);
            var dlg = new OpenFolderDialog { InitialDirectory = ok ? box.Text : null };
            if (dlg.ShowDialog() == true) box.Text = dlg.FolderName;
        }
        catch (Exception ex) { MessageBox.Show("Kunde inte öppna mappvalet: " + ex.Message); }
    }

    private (string Key, System.Windows.Controls.ComboBox Box)[] FolderBoxes => new[]
        { ("Source", SourceBox), ("Dest", DestBox) };


    private void LoadSettings()
    {
        AppSettings.Load();
        var st = AppSettings.Current;
        foreach (var (key, box) in FolderBoxes)
        {
            box.ItemsSource = st.GetHistory(key).ToList();
            box.Text = st.Get(key);
        }
    }

    private void SaveSettings()
    {
        var st = AppSettings.Current;
        foreach (var (key, box) in FolderBoxes)
        {
            st.Set(key, box.Text.Trim());
            st.Remember(key, box.Text);
            box.ItemsSource = st.GetHistory(key).ToList();
        }
        _settings?.Store();
        st.Save();
    }

    private void OpenAbout(object s, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void RefreshSummary() => SettingsSummary.Text = _settings.Summary;

    private void OpenSettings(object s, RoutedEventArgs e)
    {
        _settings.Owner = this;
        _settings.ShowDialog();
        RefreshSummary();
        SaveSettings();
    }

    private void BrowseSource(object s, RoutedEventArgs e) => Browse(SourceBox);
    private void BrowseDest(object s, RoutedEventArgs e) => Browse(DestBox);

    private void Log(string line, bool error = false) =>
        AppendLog(error ? "! " + line : line);
    private void AppendLog(string line)
    {
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private SleepGuard? _sleep;

    private void SetBusy(bool busy)
    {
        _sleep?.Dispose();
        _sleep = busy && _settings.PreventSleep ? new SleepGuard() : null;
        AnalyzeBtn.IsEnabled = !busy;
        StartBtn.IsEnabled = !busy && _items is { Count: > 0 };
        CancelBtn.IsEnabled = busy;
    }

    private async void Analyze(object s, RoutedEventArgs e) => await AnalyzeCore();

    private async Task AnalyzeCore()
    {
        string src = SourceBox.Text.Trim(), dest = DestBox.Text.Trim();
        if (src.Length == 0 || dest.Length == 0) { MessageBox.Show("Välj källa och mål först."); return; }
        StatusText.Text = "Kontrollerar mappar…";
        if (!await DirExistsAsync(src, 5000)) { StatusText.Text = "Källmappen finns inte eller svarar inte (saknas enheten/SD-kortet?)"; return; }
        if (!await DirExistsAsync(dest, 5000)) { StatusText.Text = "Målmappen finns inte eller svarar inte (saknas enheten/SD-kortet?)"; return; }
        var ff = FfmpegLocator.Find(_settings.FfmpegDir);
        if (ff is null) { MessageBox.Show("Hittar inte ffmpeg/ffprobe. Ange mapp eller lägg dem i PATH."); return; }

        _options = _settings.Build();
        var mode = _settings.NameMode;

        SaveSettings();
        _items = null;
        _runner = new ConversionRunner(ff.Value.Ffmpeg, ff.Value.Ffprobe);
        LogBox.Clear();
        _cts = new CancellationTokenSource();
        SetBusy(true);
        StatusText.Text = "Analyserar…";
        try
        {
            _items = await _runner.PrepareAsync(src, dest, _options, mode, _cts.Token, false, _settings.Flatten,
                new Progress<(int Done, int Total, string Name)>(p =>
                {
                    Bar.Maximum = Math.Max(1, p.Total);
                    Bar.Value = p.Done;
                    StatusText.Text = $"Analyserar {p.Done}/{p.Total}  {p.Name}";
                }));
            Bar.Value = 0;
            _choices = _items.Where(i => i.Error is null).Select(i =>
            {
                string rel = Path.GetRelativePath(src, i.Plan.SourceFolder);
                if (rel == ".") rel = Path.GetFileName(src.TrimEnd('\\', '/'));
                string who = i.Meta is { Artist.Length: > 0 } m ? $"{m.Artist} – {m.Title}" + (m.Genre.Length + m.Year.Length > 0 ? $"  [{m.Genre}{(m.Genre.Length > 0 && m.Year.Length > 0 ? ", " : "")}{m.Year}]" : "") : "";
                return new FolderChoice { Item = i, Rel = rel, Text = who.Length > 0 ? $"{who}   ({rel})" : $"{rel}  ->  {i.Plan.OutDir}" };
            }).ToList();
            ApplyView();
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
        catch (Exception ex)
        { Log(ex.Message, true); StatusText.Text = "Fel"; }
        finally { SetBusy(false); }
    }

    private bool _running;

    private void SaveSession()
    {
        if (_choices.Count == 0) return;
        new SessionState
        {
            Source = SourceBox.Text.Trim(), Dest = DestBox.Text.Trim(), Sort = SortBox.SelectedIndex, Filter = FilterBox.Text,
            Unchecked = _choices.Where(c => !c.IsChecked).Select(c => c.Item.Plan.SourceFolder).ToList(),
        }.Save();
    }

    private async Task TryRestoreSessionAsync()
    {
        var ses = SessionState.Load();
        if (ses is null) return;
        var ask = MessageBox.Show(this, $"En körning avbröts {ses.Saved:yyyy-MM-dd HH:mm}.\nKälla: {ses.Source}\nMål: {ses.Dest}\n\nFortsätta där du slutade? (Färdiga filer hoppas över.)",
            "Återuppta session", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) { SessionState.Clear(); return; }
        SourceBox.Text = ses.Source; DestBox.Text = ses.Dest; SortBox.SelectedIndex = Math.Clamp(ses.Sort, 0, SortBox.Items.Count - 1); FilterBox.Text = ses.Filter;
        await AnalyzeCore();
        if (_items is null) return;
        var off = new HashSet<string>(ses.Unchecked, StringComparer.OrdinalIgnoreCase);
        foreach (var c in _choices) c.IsChecked = !off.Contains(c.Item.Plan.SourceFolder);
        ApplyView();
        SessionState.Clear();
        Log("--- Sessionen återställd. Tryck Starta för att fortsätta; färdiga filer hoppas över. ---");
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
            var chosen = _choices.Where(c => c.IsChecked).Select(c => c.Item).ToList();
            if (chosen.Count == 0) { StatusText.Text = "Inga mappar valda"; return; }
            _options = _settings.Build();
            chosen = chosen.Select(i => ConversionRunner.Replan(i, _options)).ToList();
            Log($"--- Startar med: {_settings.Summary} ---");
            foreach (var it in chosen) foreach (var j in it.Jobs.Jobs) Log($"   {j.Kind}: {j.Description}");
            _running = true;
            await _runner.RunAsync(chosen, _options, progress, _cts.Token);
            SessionState.Clear();
            Log($"--- Sammanfattning: {ok} lyckades, {failures.Count} fel ---");
            foreach (string f in failures) Log(f, true);
            StatusText.Text = failures.Count == 0 ? "Klart" : $"Klart med {failures.Count} fel (se loggen)";
        }
        catch (OperationCanceledException) { StatusText.Text = "Avbruten – sparad så du kan fortsätta senare"; SaveSession(); }
        catch (Exception ex)
        { Log(ex.Message, true); StatusText.Text = "Fel"; }
        finally { _running = false; SetBusy(false); }
    }

    private void ApplyView()
    {
        if (_choices is null || SortBox is null || FilterBox is null || SelCount is null) return;
        var v = new System.Windows.Data.ListCollectionView(_choices);
        string? group = null;
        var sort = new List<(string, System.ComponentModel.ListSortDirection)>();
        const System.ComponentModel.ListSortDirection A = System.ComponentModel.ListSortDirection.Ascending;
        switch (SortBox.SelectedIndex)
        {
            case 0: group = nameof(FolderChoice.Group1); sort.Add((nameof(FolderChoice.Rel), A)); break;
            case 1: sort.Add((nameof(FolderChoice.Sortname), A)); break;
            case 2: group = nameof(FolderChoice.FirstLetter); sort.Add((nameof(FolderChoice.Artist), A)); sort.Add((nameof(FolderChoice.Title), A)); break;
            case 3: group = nameof(FolderChoice.TitleLetter); sort.Add((nameof(FolderChoice.Title), A)); sort.Add((nameof(FolderChoice.Artist), A)); break;
            case 4: group = nameof(FolderChoice.Genre); sort.Add((nameof(FolderChoice.Genre), A)); sort.Add((nameof(FolderChoice.Artist), A)); sort.Add((nameof(FolderChoice.Title), A)); break;
            case 5: group = nameof(FolderChoice.Year); sort.Add((nameof(FolderChoice.Year), A)); sort.Add((nameof(FolderChoice.Artist), A)); sort.Add((nameof(FolderChoice.Title), A)); break;
            case 6: group = nameof(FolderChoice.Language); sort.Add((nameof(FolderChoice.Language), A)); sort.Add((nameof(FolderChoice.Artist), A)); sort.Add((nameof(FolderChoice.Title), A)); break;
            case 7: group = nameof(FolderChoice.Edition); sort.Add((nameof(FolderChoice.Edition), A)); sort.Add((nameof(FolderChoice.Artist), A)); sort.Add((nameof(FolderChoice.Title), A)); break;
        }
        if (group is not null) v.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(group));
        foreach (var (p, d) in sort) v.SortDescriptions.Add(new System.ComponentModel.SortDescription(p, d));
        string f = FilterBox.Text.Trim();
        v.Filter = o => o is FolderChoice c && c.Matches(f);
        _view = v;
        FolderList.ItemsSource = v;
        UpdateSelCount();
    }

    private void UpdateSelCount() => SelCount.Text = _choices.Count == 0 ? "" : $"{_choices.Count(c => c.IsChecked)} av {_choices.Count} valda";

    private void ItemClick(object s, RoutedEventArgs e) => UpdateSelCount();
    private void SortChanged(object s, System.Windows.Controls.SelectionChangedEventArgs e) => ApplyView();
    private void FilterChanged(object s, System.Windows.Controls.TextChangedEventArgs e) => ApplyView();

    private IEnumerable<FolderChoice> Visible => _view is null ? [] : _view.Cast<FolderChoice>();

    private void SetAll(bool v)
    {
        foreach (var c in Visible) c.IsChecked = v;
        FolderList.Items.Refresh();
        UpdateSelCount();
    }

    private void SetGroup(object sender, bool v)
    {
        string name = (string)((System.Windows.Controls.Button)sender).Tag;
        foreach (var g in _view?.Groups?.OfType<System.Windows.Data.CollectionViewGroup>() ?? [])
            if (Equals(g.Name, name)) foreach (var c in g.Items.OfType<FolderChoice>()) c.IsChecked = v;
        FolderList.Items.Refresh();
        UpdateSelCount();
    }

    private void GroupAll(object s, RoutedEventArgs e) => SetGroup(s, true);
    private void GroupNone(object s, RoutedEventArgs e) => SetGroup(s, false);
    private void SelectAll(object s, RoutedEventArgs e) => SetAll(true);
    private void SelectNone(object s, RoutedEventArgs e) => SetAll(false);
    private void Cancel(object s, RoutedEventArgs e) => _cts?.Cancel();
}
