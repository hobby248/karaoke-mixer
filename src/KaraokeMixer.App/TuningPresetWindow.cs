using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace KaraokeMixer.App;

internal sealed class TuningPresetWindow : Window
{
    private readonly TextBox code = new() { Name = "PresetCode", MaxLength = TuningPreset.MaxCodeLength, TextWrapping = TextWrapping.Wrap, MinHeight = 64 };
    private readonly TextBlock values = Text("");
    private readonly TextBlock status = Text("");
    private TuningPreset? pending;

    internal TuningPresetWindow(Func<TuningPreset> capture, Func<TuningPreset, string?> apply)
    {
        Title = L.T("離線調音碼");
        status.Name = "PresetStatus"; values.Name = "PresetValues";
        Width = 560; Height = 610; MinWidth = 330; MinHeight = 330;
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(18) };
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SetResourceReference(BackgroundProperty, "AppBackground");
        Content = scroll;
        panel.Children.Add(new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(Text(L.T("匯出目前調音，或貼上對方的調音碼後預覽。全程離線，不會傳送音訊或開放遙控。")));
        var export = new WrapPanel();
        var generate = Button("產生調音碼", "PresetGenerate");
        var copy = Button("複製調音碼", "PresetCopy");
        export.Children.Add(generate); export.Children.Add(copy);
        panel.Children.Add(export);
        panel.Children.Add(code);
        var preview = Button("預覽調音", "PresetPreview");
        var confirm = Button("確認套用", "PresetApply");
        confirm.IsEnabled = copy.IsEnabled = false;
        panel.Children.Add(preview);
        panel.Children.Add(status);
        panel.Children.Add(values);
        panel.Children.Add(confirm);
        panel.Children.Add(Text(L.T("只分享混音參數。裝置、歌曲、靜音、麥克風監聽開關及帳號資料保留原設定。")));
        var close = Button("關閉視窗", "PresetClose");
        close.IsCancel = true;
        panel.Children.Add(close);

        code.TextChanged += (_, _) =>
        {
            pending = null; confirm.IsEnabled = copy.IsEnabled = false;
            status.Text = values.Text = "";
        };
        generate.Click += (_, _) =>
        {
            code.Text = capture().Encode();
            copy.IsEnabled = true;
            status.Text = L.T("已產生調音碼，可複製給其他人。");
        };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(code.Text); status.Text = L.T("已複製調音碼。"); }
            catch (ExternalException) { status.Text = L.T("無法複製，請手動選取代碼。"); }
        };
        preview.Click += (_, _) =>
        {
            pending = TuningPreset.Decode(code.Text);
            confirm.IsEnabled = pending is not null;
            status.Text = L.T(pending is null ? "調音碼無效或版本不相容，請重新複製完整代碼。" : "確認下列數值後再套用。");
            values.Text = pending is { } preset ? Describe(preset) : "";
        };
        confirm.Click += (_, _) =>
        {
            if (pending is not { } preset) return;
            if (apply(preset) is { } error) status.Text = L.T(error);
            else DialogResult = true;
        };
    }

    private static Button Button(string label, string name) => new()
    {
        Name = name, Content = L.T(label), HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 5, 8, 5), Padding = new Thickness(10, 6, 10, 6)
    };
    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) };
    private static string Describe(TuningPreset p) => string.Join("\n",
        L.F("人聲 {0}，額外增益 {1}", GainPresentation.PercentLabel(p.Mic), GainPresentation.BoostLabel(p.BoostDb)),
        L.F("噪音門：{0}，門檻 {1:0.##} dB", L.T(p.Gate ? "開啟" : "關閉"), p.GateDb),
        L.F("聽眾伴奏 {0}，自己監聽 {1}", GainPresentation.PercentLabel(p.Music), GainPresentation.PercentLabel(p.Monitor)),
        L.F("總輸出 {0}，人聲回音 {1}", GainPresentation.PercentLabel(p.Master), GainPresentation.PercentLabel(p.Echo)),
        L.F("Key：{0} 半音，OFFSET：{1} ms", p.Key, p.Offset));
}
