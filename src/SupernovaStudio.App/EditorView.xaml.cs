using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SupernovaStudio.Audio;
using SupernovaStudio.Core.Convert;
using SupernovaStudio.Core.Usdx;

namespace SupernovaStudio.App;

public partial class EditorView : UserControl
{
    public Func<string?> FfmpegDirProvider { get; set; } = () => null;

    private string? _txtPath;
    private UsdxDocument? _doc;
    private StereoPcm? _karaoke, _original;
    private float[]? _diff;
    private double _originalLag;
    private readonly TimingLedger _ledger = new();
    private double? _newFirst, _newLast;
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private bool _playing;

    public EditorView()
    {
        InitializeComponent();
        Wave.CursorChanged += s => { CursorText.Text = $"Markör: {Fmt(s)}"; if (!_playing) UpdateLyrics(s * 1000); };
        _timer.Tick += (_, _) =>
        {
            if (!_playing) return;
            Wave.PlaySec = _player.Position.TotalSeconds;
            UpdateLyrics(Wave.PlaySec * 1000);
            if (Wave.PlaySec > Wave.ViewEnd) Wave.SetView(Wave.PlaySec - 1, Wave.PlaySec - 1 + (Wave.ViewEnd - Wave.ViewStart));
            Wave.InvalidateVisual();
        };
        _timer.Start();
    }

    private static string Fmt(double s) => TimeSpan.FromSeconds(s).ToString(@"m\:ss\.fff");

    private void UpdateLyrics(double ms)
    {
        if (_doc is null) return;
        var f = LyricsDisplay.At(_doc, ms);
        LyDots.Inlines.Clear();
        for (int k = 0; k < f.Dots; k++)
            LyDots.Inlines.Add(new System.Windows.Documents.Run("● ") { Foreground = k < f.LitDots ? System.Windows.Media.Brushes.Gold : System.Windows.Media.Brushes.Gray });
        LyCur.Inlines.Clear();
        LyCur.Inlines.Add(new System.Windows.Documents.Run(f.Sung) { Foreground = System.Windows.Media.Brushes.Gold });
        LyCur.Inlines.Add(new System.Windows.Documents.Run(f.Rest));
        LyNext.Text = f.Next;
    }

    private string? Ffmpeg()
    {
        var ff = FfmpegLocator.Find(FfmpegDirProvider());
        if (ff is null) MessageBox.Show("Hittar inte ffmpeg. Ange mapp på fliken Konvertera eller lägg den i PATH.");
        return ff?.Ffmpeg;
    }

    private async void OpenTxt(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "UltraStar (*.txt)|*.txt" };
        if (dlg.ShowDialog() != true) return;
        _txtPath = dlg.FileName;
        await LoadAsync();
    }

    private async void Reload(object s, RoutedEventArgs e) { if (_txtPath is not null) await LoadAsync(); }

    private async Task LoadAsync()
    {
        string? ff = Ffmpeg();
        if (ff is null || _txtPath is null) return;
        var res = UsdxParser.Parse(File.ReadAllBytes(_txtPath));
        if (!res.Success) { MessageBox.Show($"Kunde inte tolka filen: {res.Error}"); return; }
        _doc = res.Document!;
        _ledger.Clear(); _newFirst = _newLast = null; RefreshLedger();
        string dir = Path.GetDirectoryName(_txtPath)!;
        string audio = string.IsNullOrEmpty(_doc.Audio) ? "" : Path.Combine(dir, _doc.Audio);
        if (!File.Exists(audio))
        {
            // Många låtar har ljudet bara i videofilen.
            audio = Directory.EnumerateFiles(dir).FirstOrDefault(f =>
                new[] { ".mp4", ".avi", ".mkv", ".webm", ".mpg", ".mpeg" }.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) ?? "";
        }
        if (!File.Exists(audio)) { MessageBox.Show("Varken ljudfil (#MP3/#AUDIO) eller videofil hittas."); return; }
        InfoText.Text = "Läser ljud…";
        try
        {
            _karaoke = await StereoPcm.DecodeAsync(ff, audio);
            _diff = null; _original = null;
            _player.Open(new Uri(audio));
            Wave.Doc = _doc;
            ApplyFilter();
            Wave.FitAll();
            InfoText.Text = $"{_doc.Title} – {_doc.Artist}   GAP {_doc.GapMs} ms, längd {Fmt(_karaoke.DurationSeconds)}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { InfoText.Text = ex.Message; }
    }

    private async void OpenOriginal(object s, RoutedEventArgs e)
    {
        if (_karaoke is null) { MessageBox.Show("Öppna en .txt först."); return; }
        string? ff = Ffmpeg(); if (ff is null) return;
        var dlg = new OpenFileDialog { Filter = "Ljud och video|*.mp3;*.m4a;*.wav;*.flac;*.ogg;*.mp4;*.avi;*.mkv;*.webm;*.mpg;*.mpeg|Alla filer|*.*" };
        if (dlg.ShowDialog() != true) return;
        InfoText.Text = "Läser original och synkar…";
        try
        {
            _original = await StereoPcm.DecodeAsync(ff, dlg.FileName);
            var k = _karaoke; var o = _original;
            await Task.Run(() =>
            {
                var km = k.Apply(ChannelFilter.Mid); var om = o.Apply(ChannelFilter.Mid);
                _originalLag = Alignment.FindLagSeconds(km, om, k.SampleRate);
                _diff = Alignment.Difference(km, om, k.SampleRate, _originalLag);
            });
            InfoText.Text = $"Originalet ligger {_originalLag * 1000:0.#} ms {(_originalLag >= 0 ? "efter" : "före")} karaoke";
            FilterBox.SelectedIndex = 4;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { InfoText.Text = ex.Message; }
    }

    private float[]? CurrentSignal()
    {
        if (_karaoke is null) return null;
        return FilterBox.SelectedIndex switch
        {
            0 => _karaoke.Apply(ChannelFilter.Mid),
            1 => _karaoke.Apply(ChannelFilter.Side),
            2 => _karaoke.Left,
            3 => _karaoke.Right,
            _ => _diff,
        };
    }

    private void ApplyFilter()
    {
        if (_karaoke is null) return;
        var sig = CurrentSignal();
        if (sig is null) { InfoText.Text = "Välj en original-mp3 först för differens."; return; }
        Wave.SetSamples(sig, _karaoke.SampleRate);
    }

    private void FilterChanged(object s, SelectionChangedEventArgs e) => ApplyFilter();

    private void SuggestOnset(object s, RoutedEventArgs e)
    {
        var sig = CurrentSignal();
        if (sig is null || _karaoke is null || _doc is null) return;
        var t = VocalDetector.FirstActiveSeconds(sig, _karaoke.SampleRate);
        var span = TimingEdit.SpanMs(_doc);
        if (t is null) { InfoText.Text = "Hittade ingen tydlig sång i den här kanalen."; return; }
        Wave.CursorSec = t.Value; Wave.InvalidateVisual();
        CursorText.Text = $"Markör: {Fmt(t.Value)}";
        double firstNote = span is { } sp ? sp.First / 1000.0 : double.NaN;
        InfoText.Text = $"Förslag: sång börjar ≈ {Fmt(t.Value)} (första noten {Fmt(firstNote)}, skillnad {(t.Value - firstNote) * 1000:0} ms). Ett förslag – lyssna!";
    }

    private void PlayPause(object s, RoutedEventArgs e)
    {
        if (_karaoke is null) return;
        if (_playing) { _player.Pause(); _playing = false; PlayBtn.Content = "▶ Spela från markör"; Wave.PlaySec = -1; Wave.InvalidateVisual(); return; }
        _player.Position = TimeSpan.FromSeconds(Wave.CursorSec);
        _player.Play(); _playing = true; PlayBtn.Content = "⏸ Paus";
    }

    private void ZoomOut(object s, RoutedEventArgs e) => Wave.Zoom(2, Wave.CursorSec);
    private void FitAll(object s, RoutedEventArgs e) => Wave.FitAll();
    private void ZoomCursor(object s, RoutedEventArgs e) => Wave.SetView(Wave.CursorSec - 1.5, Wave.CursorSec + 1.5);

    private bool TryDelta(out double d)
    {
        if (double.TryParse(DeltaBox.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return true;
        MessageBox.Show("Ange ändringen i millisekunder."); return false;
    }

    private void ShiftFromCursor(object s, RoutedEventArgs e)
    {
        if (_doc is null || !TryDelta(out double d)) return;
        TimingEdit.ShiftFrom(_doc, Wave.CursorSec * 1000, d, _ledger); AfterEdit();
    }

    private void ShiftAllClick(object s, RoutedEventArgs e)
    {
        if (_doc is null || !TryDelta(out double d)) return;
        TimingEdit.ShiftAll(_doc, d, _ledger); AfterEdit();
    }

    private void SetFirst(object s, RoutedEventArgs e) { _newFirst = Wave.CursorSec * 1000; TryStretch(); }
    private void SetLast(object s, RoutedEventArgs e) { _newLast = Wave.CursorSec * 1000; TryStretch(); }

    private void TryStretch()
    {
        if (_doc is null) return;
        if (_newFirst is null || _newLast is null) { InfoText.Text = "Markera nu även det andra ordet (första och sista) och tryck på dess knapp."; return; }
        var span = TimingEdit.SpanMs(_doc);
        if (span is null || _newLast <= _newFirst) { InfoText.Text = "Sista ordet måste ligga efter första."; return; }
        TimingEdit.Stretch(_doc, span.Value.First, span.Value.Last, _newFirst.Value, _newLast.Value, _ledger);
        _newFirst = _newLast = null; AfterEdit();
    }

    private void AfterEdit() { Wave.Doc = _doc; Wave.InvalidateVisual(); RefreshLedger(); }

    private void RefreshLedger()
    {
        LedgerList.ItemsSource = _ledger.Entries.Select(x => x.Description).ToList();
        LedgerText.Text = $"Tillagt {_ledger.AddedMs:0.#} ms, borttaget {_ledger.RemovedMs:0.#} ms, netto {_ledger.NetMs:+0.#;-0.#;0} ms   (ändringar sparas inte till filen än)";
    }
}
