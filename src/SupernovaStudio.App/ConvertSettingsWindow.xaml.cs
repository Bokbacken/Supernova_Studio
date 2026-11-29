using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SupernovaStudio.Core.Convert;

namespace SupernovaStudio.App;

/// <summary>Quality and optimisation options for the Convert tab. Kept alive and hidden on close so values persist.</summary>
public partial class ConvertSettingsWindow : Window
{
    public ConvertSettingsWindow()
    {
        InitializeComponent();
        var st = AppSettings.Current;
        foreach (var c in Checks) if (st.Values.TryGetValue("chk." + c.Name, out var v)) c.IsChecked = v == "1";
        foreach (var c in Combos) if (int.TryParse(st.Get("cmb." + c.Name), out int i) && i >= 0 && i < c.Items.Count) c.SelectedIndex = i;
        Closing += OnClosing;
    }

    public bool AllowClose { get; set; }

    private CheckBox[] Checks => new[] { QsvBox, HwBox, AviLightBox, NoUpscaleBox, Mp4OnlyBox, RepairBox, SleepBox, ForceBox };
    private ComboBox[] Combos => new[] { AviAspectBox, WebAspectBox, WebKbpsBox, AviQBox, AviFpsBox, JobsBox };

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        Store();
        if (AllowClose) return;
        e.Cancel = true;
        Hide();
    }

    public void Store()
    {
        var st = AppSettings.Current;
        foreach (var c in Checks) st.Set("chk." + c.Name, c.IsChecked == true ? "1" : "0");
        foreach (var c in Combos) st.Set("cmb." + c.Name, c.SelectedIndex.ToString());
    }

    private void CloseClick(object sender, RoutedEventArgs e) { Store(); Hide(); }

    private static int Num(ComboBox b) => int.Parse(((ComboBoxItem)b.SelectedItem).Content.ToString()!);

    /// <summary>Options from this dialog; <paramref name="webMp4"/> comes from the main window's checkbox.</summary>
    public ConvertOptions Build(bool webMp4) => new()
    {
        AviAspect = (AviAspectMode)AviAspectBox.SelectedIndex,
        WebAspect = (WebAspectMode)WebAspectBox.SelectedIndex,
        WebMp4 = webMp4,
        Mp4Only = Mp4OnlyBox.IsChecked == true || RepairBox.IsChecked == true,
        RepairUpscaled = RepairBox.IsChecked == true,
        AviLightAudio = AviLightBox.IsChecked == true,
        WebKbps = Num(WebKbpsBox),
        Quality = Num(AviQBox),
        Fps = Num(AviFpsBox),
        Jobs = Num(JobsBox),
        NoUpscale = NoUpscaleBox.IsChecked == true || RepairBox.IsChecked == true,
        HwDecode = HwBox.IsChecked == true,
        Mp4Qsv = QsvBox.IsChecked == true,
        Force = ForceBox.IsChecked == true,
    };

    public bool PreventSleep => SleepBox.IsChecked == true;

    public string Summary =>
        $"AVI q{Num(AviQBox)} {Num(AviFpsBox)} fps{(AviLightBox.IsChecked == true ? " lätt ljud" : "")} · MP4 {Num(WebKbpsBox)} kbit/s{(QsvBox.IsChecked == true ? " QSV" : "")} · {Num(JobsBox)} jobb{(ForceBox.IsChecked == true ? " · skriv över" : "")}";
}
