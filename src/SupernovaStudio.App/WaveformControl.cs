using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SupernovaStudio.Core.Usdx;

namespace SupernovaStudio.App;

/// <summary>Zoomable waveform with the song's notes and lyrics drawn on top. Wheel = zoom at the pointer, right-drag = pan, left-click = cursor.</summary>
public sealed class WaveformControl : FrameworkElement
{
    private float[]? _samples;
    private int _rate = 44100;
    private bool _panning;
    private double _panX, _panStart;

    public UsdxDocument? Doc { get; set; }
    public double ViewStart { get; private set; }
    public double ViewEnd { get; private set; } = 10;
    public double CursorSec { get; set; }
    public double PlaySec { get; set; } = -1;
    public double DurationSec => _samples is null ? (Doc is null ? 0 : 600) : (double)_samples.Length / _rate;
    public event Action<double>? CursorChanged;
    public event Action? ViewChanged;

    public void SetSamples(float[]? s, int rate)
    {
        _samples = s; _rate = rate;
        if (s is not null && ViewEnd > DurationSec) FitAll();
        InvalidateVisual();
    }

    public void FitAll() { ViewStart = 0; ViewEnd = Math.Max(1, DurationSec); InvalidateVisual(); ViewChanged?.Invoke(); }

    public void SetView(double start, double end)
    {
        double len = Math.Clamp(end - start, 0.05, Math.Max(0.05, DurationSec));
        start = Math.Clamp(start, 0, Math.Max(0, DurationSec - len));
        ViewStart = start; ViewEnd = start + len; InvalidateVisual(); ViewChanged?.Invoke();
    }

    public void Zoom(double factor, double centerSec)
    {
        double len = (ViewEnd - ViewStart) * factor;
        double rel = (centerSec - ViewStart) / (ViewEnd - ViewStart);
        SetView(centerSec - rel * len, centerSec - rel * len + len);
    }

    private double XToSec(double x) => ViewStart + x / Math.Max(1, ActualWidth) * (ViewEnd - ViewStart);
    private double SecToX(double s) => (s - ViewStart) / (ViewEnd - ViewStart) * ActualWidth;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 0.8 : 1.25, XToSec(e.GetPosition(this).X));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        double x = e.GetPosition(this).X;
        if (e.ChangedButton == MouseButton.Left) { CursorSec = Math.Max(0, XToSec(x)); CursorChanged?.Invoke(CursorSec); InvalidateVisual(); }
        else if (e.ChangedButton == MouseButton.Right) { _panning = true; _panX = x; _panStart = ViewStart; CaptureMouse(); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_panning) return;
        double dx = e.GetPosition(this).X - _panX;
        SetView(_panStart - dx / Math.Max(1, ActualWidth) * (ViewEnd - ViewStart), _panStart - dx / Math.Max(1, ActualWidth) * (ViewEnd - ViewStart) + (ViewEnd - ViewStart));
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Right) { _panning = false; ReleaseMouseCapture(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
        if (w < 2 || h < 2) return;
        double mid = h * 0.4;

        if (_samples is not null)
        {
            var (mn, mx) = Audio.Waveform.Peaks(_samples, _rate, ViewStart, ViewEnd, (int)w);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(90, 170, 230)), 1); pen.Freeze();
            for (int x = 0; x < mn.Length; x++)
                dc.DrawLine(pen, new Point(x + 0.5, mid - mx[x] * mid), new Point(x + 0.5, mid - mn[x] * mid));
        }

        if (Doc is not null) DrawNotes(dc, w, h);

        DrawRuler(dc, w, h);
        var cur = new Pen(Brushes.Orange, 1); cur.Freeze();
        double cx = SecToX(CursorSec);
        if (cx >= 0 && cx <= w) dc.DrawLine(cur, new Point(cx, 0), new Point(cx, h));
        if (PlaySec >= 0)
        {
            double px = SecToX(PlaySec);
            if (px >= 0 && px <= w) dc.DrawLine(new Pen(Brushes.Lime, 1), new Point(px, 0), new Point(px, h));
        }
    }

    private void DrawNotes(DrawingContext dc, double w, double h)
    {
        var notes = Doc!.Phrases.SelectMany(p => p.Notes).Where(n => n.Kind != NoteKind.Freestyle).ToList();
        int lo = notes.Count == 0 ? 0 : notes.Min(n => (int)n.Pitch), hi = notes.Count == 0 ? 1 : Math.Max(lo + 1, notes.Max(n => (int)n.Pitch));
        double top = h * 0.65, bot = h - 18, laneH = (bot - top) / (hi - lo + 1);
        var fill = new SolidColorBrush(Color.FromArgb(170, 255, 190, 60)); fill.Freeze();
        var gold = new SolidColorBrush(Color.FromArgb(200, 255, 230, 80)); gold.Freeze();
        var tf = new Typeface("Segoe UI");
        foreach (var p in Doc.Phrases)
            foreach (var n in p.Notes)
            {
                double s = n.StartMs / 1000.0, e = n.EndMs / 1000.0;
                if (e < ViewStart || s > ViewEnd) continue;
                double x1 = SecToX(s), x2 = Math.Max(x1 + 1, SecToX(e));
                double y = n.Kind == NoteKind.Freestyle ? top : bot - (n.Pitch - lo + 1) * laneH;
                dc.DrawRectangle(n.Kind is NoteKind.Golden or NoteKind.GoldenRap ? gold : fill, null, new Rect(x1, y, x2 - x1, Math.Max(3, laneH - 1)));
                if (x2 - x1 > 14 && !string.IsNullOrWhiteSpace(n.Text))
                {
                    var ft = new FormattedText(UsdxParser.ToDisplayText(n.Text).Trim(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 12, Brushes.White, 1.0);
                    ft.MaxTextWidth = Math.Max(1, x2 - x1); ft.MaxLineCount = 1; ft.Trimming = TextTrimming.None;
                    dc.DrawText(ft, new Point(x1 + 1, h * 0.42 + (n.Pitch - lo) % 3 * 14));
                }
            }
    }

    private void DrawRuler(DrawingContext dc, double w, double h)
    {
        double span = ViewEnd - ViewStart;
        double step = new[] { 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 30, 60 }.FirstOrDefault(s => s * w / span >= 70, 60);
        var pen = new Pen(Brushes.Gray, 1); pen.Freeze();
        var tf = new Typeface("Segoe UI");
        for (double t = Math.Ceiling(ViewStart / step) * step; t < ViewEnd; t += step)
        {
            double x = SecToX(t);
            dc.DrawLine(pen, new Point(x, h - 6), new Point(x, h));
            var ft = new FormattedText(TimeSpan.FromSeconds(t).ToString(step < 1 ? @"m\:ss\.fff" : @"m\:ss"), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 10, Brushes.Gray, 1.0);
            dc.DrawText(ft, new Point(x + 2, h - 17));
        }
    }
}
