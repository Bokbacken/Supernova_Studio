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
    // When the audio is the video file itself, VIDEOGAP is where the song starts in that file: skip it.
    private double _audioSkip;
    private double VideoOffsetSec => _audioSkip > 0 ? _audioSkip : (_doc?.VideoGapMs ?? 0) / 1000.0;

    public EditorView()
    {
        InitializeComponent();
        Wave.CursorChanged += s =>
        {
            CursorText.Text = $"Markör: {Fmt(s)}";
            if (_playing) return;
            UpdateLyrics(s * 1000);
            SeekVideo(s);
        };
        Wave.ViewChanged += SyncScroll;
        _timer.Tick += (_, _) =>
        {
            if (!_playing) return;
            Wave.PlaySec = _player.Position.TotalSeconds - _audioSkip;
            UpdateLyrics(Wave.PlaySec * 1000);
            if (_videoReady && _doc is not null)
            {
                double target = Wave.PlaySec + VideoOffsetSec;
                if (target >= 0 && Math.Abs(Video.Position.TotalSeconds - target) > 0.15) Video.Position = TimeSpan.FromSeconds(target);
            }
            if (Wave.PlaySec > Wave.ViewEnd) Wave.SetView(Wave.PlaySec - 1, Wave.PlaySec - 1 + (Wave.ViewEnd - Wave.ViewStart));
            Wave.InvalidateVisual();
        };
        _timer.Start();
    }

    private string? _videoPath;
    private bool _videoReady, _syncingScroll;
    private static readonly string[] VideoExt = { ".mp4", ".avi", ".mkv", ".webm", ".mpg", ".mpeg" };

    private void SyncScroll()
    {
        _syncingScroll = true;
        double len = Wave.ViewEnd - Wave.ViewStart;
        WaveScroll.ViewportSize = len;
        WaveScroll.Minimum = 0;
        WaveScroll.Maximum = Math.Max(0, Wave.DurationSec - len);
        WaveScroll.LargeChange = len * 0.9;
        WaveScroll.SmallChange = len * 0.1;
        WaveScroll.Value = Wave.ViewStart;
        _syncingScroll = false;
    }

    private void WaveScrolled(object s, System.Windows.Controls.Primitives.ScrollEventArgs e)
    {
        if (_syncingScroll) return;
        double len = Wave.ViewEnd - Wave.ViewStart;
        Wave.SetView(e.NewValue, e.NewValue + len);
    }

    private void SeekVideo(double audioSec)
    {
        if (!_videoReady || _doc is null) return;
        Video.Position = TimeSpan.FromSeconds(Math.Max(0, audioSec + VideoOffsetSec));
    }

    private void VideoFailed(object s, ExceptionRoutedEventArgs e) { _videoReady = false; VideoText.Text = "Videon kan inte visas här: " + e.ErrorException.Message; }

    private void LoadVideo(string dir, string audio)
    {
        _videoReady = false; Video.Source = null;
        _videoPath = VideoExt.Contains(Path.GetExtension(audio), StringComparer.OrdinalIgnoreCase)
            ? audio
            : Directory.EnumerateFiles(dir).FirstOrDefault(f => VideoExt.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        if (_videoPath is null) { VideoText.Text = "Ingen video i mappen."; return; }
        Video.MediaOpened += OnVideoOpened;
        Video.Source = new Uri(_videoPath);
        Video.Play(); Video.Pause();
    }

    private void OnVideoOpened(object s, RoutedEventArgs e)
    {
        Video.MediaOpened -= OnVideoOpened;
        _videoReady = true; UpdateVideoText();
    }

    private void UpdateVideoText() =>
        VideoText.Text = _doc is null ? "" : $"VIDEOGAP {_doc.VideoGapMs / 1000.0:0.###} s   ({Path.GetFileName(_videoPath)})";

    private void VStep(object s, RoutedEventArgs e)
    {
        if (!_videoReady || _playing) return;
        double ms = double.Parse((string)((Button)s).Tag, System.Globalization.CultureInfo.InvariantCulture);
        Video.Position = TimeSpan.FromMilliseconds(Math.Max(0, Video.Position.TotalMilliseconds + ms));
        VideoText.Text = $"Videons tid {Fmt(Video.Position.TotalSeconds)}   VIDEOGAP {_doc!.VideoGapMs / 1000.0:0.###} s";
    }

    private async void TrimVideo(object s, RoutedEventArgs e)
    {
        try
        {
            if (_doc is null || _txtPath is null) { InfoText.Text = "Öppna en låt först."; return; }
            if (_doc.VideoGapMs <= 0) { InfoText.Text = "VIDEOGAP är 0 eller negativ – inget att kapa."; return; }
            string? ff = Ffmpeg(); if (ff is null) return;
            double skip = _doc.VideoGapMs / 1000.0;
            string dir = Path.GetDirectoryName(_txtPath)!;
            // ESP-filen (.avi) och webbfilen (.mp4) är samma film och måste kapas lika.
            var files = await Task.Run(() => Directory.GetFiles(dir)
                .Where(f => VideoTrim.IsSupported(f) && !Path.GetFileName(f).Contains(".trim.", StringComparison.OrdinalIgnoreCase))
                .ToList());
            var others = VideoExt.Where(x => x is not ".mp4" and not ".avi").Any(x => Directory.GetFiles(dir, "*" + x).Length > 0);
            if (files.Count == 0) { InfoText.Text = "Hittar ingen .mp4/.avi i mappen."; return; }
            string list = string.Join("\n", files.Select(f => "  " + Path.GetFileName(f)));
            if (MessageBox.Show(
                    $"Kapar bort de första {skip:0.###} s ur:\n{list}\n\n(omkodning, tar en stund)\n" +
                    "Originalen sparas som <fil>.orig, VIDEOGAP sätts till 0 och .txt sparas.\n" +
                    (others ? "OBS: andra videoformat i mappen kapas inte.\n" : "") +
                    "Kör sedan Konvertera på låten för att få rätt format till enheten.\n\nFortsätta?",
                    "Kapa video", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;

            if (_playing) PlayPause(this, new RoutedEventArgs());
            Video.Source = null; _videoReady = false; _player.Close();

            var done = new List<string>();
            foreach (string f in files)
            {
                InfoText.Text = $"Kapar {Path.GetFileName(f)} ({done.Count + 1}/{files.Count})… (ffmpeg)";
                string? err = await VideoTrim.RunAsync(ff, f, skip);
                if (err is not null)
                {
                    foreach (string d in done) try { File.Delete(VideoTrim.TempPath(d)); } catch (IOException) { }
                    InfoText.Text = $"{Path.GetFileName(f)}: {err} Inget ändrades.";
                    await LoadAsync();
                    return;
                }
                done.Add(f);
            }

            // Byt först när alla lyckats, så filerna aldrig hamnar olika.
            foreach (string f in files)
            {
                string orig = f + ".orig";
                if (!File.Exists(orig)) File.Move(f, orig); else File.Delete(f);
                File.Move(VideoTrim.TempPath(f), f);
            }

            // Är ljudet videofilen följer START/END (filtid) med kapningen.
            uint skipMs = (uint)_doc.VideoGapMs;
            if (_audioSkip > 0)
            {
                _doc.StartMs = _doc.StartMs > skipMs ? _doc.StartMs - skipMs : 0;
                _doc.EndMs = _doc.EndMs > skipMs ? _doc.EndMs - skipMs : 0;
            }
            _doc.VideoGapMs = 0;
            SaveTxt(this, new RoutedEventArgs());
        }
        catch (Exception ex) { InfoText.Text = "Kunde inte kapa: " + ex.Message; }
    }
    private void UpdateTagsText()
    {
        TagsText.Text = _doc is null ? "" : $"GAP {_doc.GapMs} ms   START {(_doc.StartMs > 0 ? Fmt(_doc.StartMs / 1000.0) : "–")}   STOP {(_doc.EndMs > 0 ? Fmt(_doc.EndMs / 1000.0) : "–")}";
        RefreshValueBoxes();
    }

    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    private void RefreshValueBoxes()
    {
        if (FirstWordBox is null) return;
        if (_doc is null) { FirstWordBox.Text = StartBox.Text = EndBox.Text = VGapBox.Text = ""; return; }
        var span = TimingEdit.SpanMs(_doc);
        FirstWordBox.Text = span is { } sp ? sp.First.ToString("0", Inv) : "";
        StartBox.Text = _doc.StartMs > 0 ? (_doc.StartMs / 1000.0).ToString("0.###", Inv) : "";
        EndBox.Text = _doc.EndMs > 0 ? (_doc.EndMs / 1000.0).ToString("0.###", Inv) : "";
        VGapBox.Text = (_doc.VideoGapMs / 1000.0).ToString("0.###", Inv);
    }

    private static bool TryNum(string text, out double v)
    {
        text = text.Trim().Replace(',', '.');
        v = 0;
        if (text.Length == 0) return true;
        return double.TryParse(text, System.Globalization.NumberStyles.Float, Inv, out v) && v >= 0;
    }

    private void ApplyValues(object s, RoutedEventArgs e)
    {
        if (_doc is null) return;
        if (!TryNum(FirstWordBox.Text, out double first) || !TryNum(StartBox.Text, out double start) || !TryNum(EndBox.Text, out double end))
        { InfoText.Text = "Ogiltigt tal i något fält."; return; }
        bool vgOk = double.TryParse(VGapBox.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, Inv, out double vg);
        if (VGapBox.Text.Trim().Length > 0 && !vgOk) { InfoText.Text = "Ogiltigt VIDEOGAP."; return; }
        if (end > 0 && start >= end) { InfoText.Text = "START måste vara före STOP."; return; }
        var span = TimingEdit.SpanMs(_doc);
        double delta = span is { } sp && FirstWordBox.Text.Trim().Length > 0 ? first - sp.First : 0;
        _doc.StartMs = (uint)Math.Round(start * 1000);
        _doc.EndMs = (uint)Math.Round(end * 1000);
        if (vgOk) _doc.VideoGapMs = (int)Math.Round(vg * 1000);
        if (Math.Abs(delta) >= 0.5) { TimingEdit.ShiftAll(_doc, delta, _ledger); AfterEdit(); }
        UpdateTagsText();
        if (_videoReady) UpdateVideoText();
        InfoText.Text = "Värden tillämpade (sparas med Spara till .txt).";
    }

    private void SuggestValues(object s, RoutedEventArgs e)
    {
        var sig = CurrentSignal();
        if (sig is null || _karaoke is null || _doc is null) { InfoText.Text = "Ladda en låt först."; return; }
        var t = VocalDetector.FirstActiveSeconds(sig, _karaoke.SampleRate);
        if (t is null) { InfoText.Text = "Hittade ingen tydlig sång i den här kanalen."; return; }
        Wave.CursorSec = t.Value; Wave.InvalidateVisual();
        CursorText.Text = $"Markör: {Fmt(t.Value)}";
        FirstWordBox.Text = (t.Value * 1000).ToString("0", Inv);
        StartBox.Text = Math.Max(0, t.Value + _audioSkip - 3).ToString("0.###", Inv);
        InfoText.Text = $"Förslag: första ordet {t.Value * 1000:0} ms, START {StartBox.Text} s. Lyssna och justera, tryck sedan Använd värden. Ett förslag, inte verifierat.";
    }

    private void SetStart(object s, RoutedEventArgs e)
    {
        if (_doc is null) return;
        _doc.StartMs = (uint)Math.Max(0, Math.Round((Wave.CursorSec + _audioSkip) * 1000));
        UpdateTagsText();
        InfoText.Text = $"START = {_doc.StartMs / 1000.0:0.###} s i filen (sparas med Spara till .txt).";
    }

    private void SetEnd(object s, RoutedEventArgs e)
    {
        if (_doc is null) return;
        _doc.EndMs = (uint)Math.Max(0, Math.Round((Wave.CursorSec + _audioSkip) * 1000));
        UpdateTagsText();
        InfoText.Text = $"STOP (#END) = {_doc.EndMs} ms i filen (sparas med Spara till .txt).";
    }

    private void ClearStartEnd(object s, RoutedEventArgs e)
    {
        if (_doc is null) return;
        _doc.StartMs = 0; _doc.EndMs = 0; UpdateTagsText();
        InfoText.Text = "START och STOP borttagna (sparas med Spara till .txt).";
    }

    private void SetVideoGap(object s, RoutedEventArgs e)
    {
        if (!_videoReady || _doc is null) return;
        _doc.VideoGapMs = (int)Math.Round(Video.Position.TotalMilliseconds - Wave.CursorSec * 1000);
        UpdateVideoText();
        InfoText.Text = "VIDEOGAP ändrad (sparas inte till filen än).";
    }

    private void MoveToCursor(object s, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var span = TimingEdit.SpanMs(_doc);
        if (span is null) return;
        TimingEdit.ShiftAll(_doc, Wave.CursorSec * 1000 - span.Value.First, _ledger); AfterEdit();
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
        try
        {
            // En saknad enhet (SD-läsare/nätverk) kan göra Directory.Exists segt; ge upp efter 1,5 s.
            string? start = AppSettings.Current.Get("EditorDir");
            if (!string.IsNullOrEmpty(start))
            {
                var check = Task.Run(() => Directory.Exists(start));
                if (await Task.WhenAny(check, Task.Delay(1500)) != check || !await check) start = null;
            }
            var dlg = new OpenFileDialog { Filter = "UltraStar (*.txt)|*.txt" };
            if (start is not null) dlg.InitialDirectory = start;
            if (dlg.ShowDialog() != true) return;
            _txtPath = dlg.FileName;
            AppSettings.Current.Set("EditorDir", Path.GetDirectoryName(_txtPath) ?? "");
            AppSettings.Current.Save();
            await LoadAsync();
        }
        catch (Exception ex) { InfoText.Text = "Kunde inte öppna: " + ex.Message; }
    }

    private async void Reload(object s, RoutedEventArgs e)
    {
        if (_txtPath is null) return;
        try { await LoadAsync(); }
        catch (Exception ex) { InfoText.Text = "Kunde inte läsa: " + ex.Message; }
    }

    private async Task LoadAsync()
    {
        string? ff = Ffmpeg();
        if (ff is null || _txtPath is null) return;
        InfoText.Text = "Läser fil…";
        byte[] bytes;
        string[] siblings;
        try
        {
            string d0 = Path.GetDirectoryName(_txtPath)!;
            (bytes, siblings) = await Task.Run(() => (File.ReadAllBytes(_txtPath), Directory.GetFiles(d0)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InfoText.Text = "Filen går inte att läsa (är SD-kortet isatt?): " + ex.Message;
            return;
        }
        var res = UsdxParser.Parse(bytes);
        if (!res.Success) { MessageBox.Show($"Kunde inte tolka filen: {res.Error}"); return; }
        _doc = res.Document!;
        _ledger.Clear(); _newFirst = _newLast = null; RefreshLedger();
        string dir = Path.GetDirectoryName(_txtPath)!;
        string audio = string.IsNullOrEmpty(_doc.Audio) ? "" : Path.Combine(dir, _doc.Audio);
        if (!File.Exists(audio))
        {
            // Många låtar har ljudet bara i videofilen.
            audio = siblings.FirstOrDefault(f =>
                new[] { ".mp4", ".avi", ".mkv", ".webm", ".mpg", ".mpeg" }.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) ?? "";
        }
        if (!File.Exists(audio)) { MessageBox.Show("Varken ljudfil (#MP3/#AUDIO) eller videofil hittas."); return; }
        InfoText.Text = "Läser ljud…";
        try
        {
            _karaoke = await StereoPcm.DecodeAsync(ff, audio);
            bool audioIsVideo = VideoExt.Contains(Path.GetExtension(audio), StringComparer.OrdinalIgnoreCase);
            _audioSkip = audioIsVideo && _doc.VideoGapMs > 0 ? _doc.VideoGapMs / 1000.0 : 0;
            if (_audioSkip > 0)
            {
                int n = Math.Min(_karaoke.Length, (int)(_audioSkip * _karaoke.SampleRate));
                _karaoke = new StereoPcm(_karaoke.Left[n..], _karaoke.Right[n..], _karaoke.SampleRate);
            }
            _diff = null; _original = null;
            _player.Open(new Uri(audio));
            LoadVideo(dir, audio);
            Wave.Doc = _doc;
            ApplyFilter();
            Wave.FitAll();
            UpdateTagsText();
            SyncScroll();
            InfoText.Text = $"{_doc.Title} – {_doc.Artist}   GAP {_doc.GapMs} ms, längd {Fmt(_karaoke.DurationSeconds)}" +
                (_audioSkip > 0 ? $"   Hoppar över första {_audioSkip:0.##} s av filen (VIDEOGAP, ljudet är videofilen)" : "");
        }
        catch (Exception ex) { InfoText.Text = "Fel: " + ex.Message; }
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
        if (_playing) { _player.Pause(); if (_videoReady) Video.Pause(); _playing = false; PlayBtn.Content = "▶ Spela från markör"; Wave.PlaySec = -1; Wave.InvalidateVisual(); return; }
        _player.Position = TimeSpan.FromSeconds(Wave.CursorSec + _audioSkip);
        _player.Play(); _playing = true; PlayBtn.Content = "⏸ Paus";
        if (_videoReady) { SeekVideo(Wave.CursorSec); Video.Play(); }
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
        int ov = TimingEdit.ShiftFrom(_doc, Wave.CursorSec * 1000, d, _ledger); AfterEdit();
        if (ov > 0) InfoText.Text = $"Varning: {ov} flyttade noter överlappar noter före markören.";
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

    private async void SaveTxt(object s, RoutedEventArgs e)
    {
        if (_doc is null || _txtPath is null) return;
        var enc = new System.Text.UTF8Encoding(false);
        try
        {
            string orig = File.ReadAllText(_txtPath, enc);
            var r = UsdxWriter.Apply(orig, _doc);
            if (r.Error is not null) { InfoText.Text = "Kunde inte spara: " + r.Error; return; }
            string origCopy = _txtPath + ".orig";
            if (!File.Exists(origCopy)) File.Copy(_txtPath, origCopy);
            File.WriteAllText(_txtPath, r.Text!, enc);
            InfoText.Text = $"Sparat. GAP {r.NewGapMs} ms, {r.ChangedNotes} rader ändrade (max avrundning {r.MaxErrorMs:0} ms, 1 beat-upplösning). Originalet ligger kvar som .txt.orig";
            await LoadAsync();
        }
        catch (Exception ex) { InfoText.Text = "Kunde inte spara (är SD-kortet kvar?): " + ex.Message; }
    }

    private void AfterEdit() { UpdateTagsText(); UpdateVideoText(); Wave.Doc = _doc; Wave.InvalidateVisual(); RefreshLedger(); }

    private void RefreshLedger()
    {
        LedgerList.ItemsSource = _ledger.Entries.Select(x => x.Description).ToList();
        LedgerText.Text = $"Tillagt {_ledger.AddedMs:0.#} ms, borttaget {_ledger.RemovedMs:0.#} ms, netto {_ledger.NetMs:+0.#;-0.#;0} ms   (ändringar sparas inte till filen än)";
    }
}
