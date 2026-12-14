using System.Windows;
using System.Windows.Controls;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private void Navigation_Checked(object sender, RoutedEventArgs e)
    {
        if (initialized && sender is RadioButton { Tag: string page }) ShowPage(page);
    }

    private void ShowPage(string page)
    {
        MixerPage.Visibility = page == "mixer" ? Visibility.Visible : Visibility.Collapsed;
        DevicesPage.Visibility = page == "devices" ? Visibility.Visible : Visibility.Collapsed;
        RecordingsPage.Visibility = page == "recordings" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            "devices" => ("裝置與來源", "設定一次，安心開唱。"),
            "recordings" => ("錄音與檔案", "把這次的好聲音留下來。"),
            "settings" => ("遙控與設定", "需要時再打開，唱歌時更專注。"),
            _ => ("混音台", "你的聲音，調成剛剛好。")
        };
        MainScroll.ScrollToTop();
    }

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!initialized) return;
        bool compact = ActualWidth < 900;
        NavigationWidth.Width = new GridLength(compact ? 64 : 176);
        BrandHeader.Margin = new Thickness(compact ? 0 : 8, 0, 0, 28);
        BrandIcon.Margin = new Thickness(0, 0, compact ? 0 : 10, 0);
        foreach (var tab in new[] { NavMixer, NavDevices, NavRecordings, NavSettings }) tab.Padding = new Thickness(compact ? 6 : 12);
        foreach (var label in new FrameworkElement[] { BrandWords, NavMixerLabel, NavDevicesLabel, NavRecordingsLabel, NavSettingsLabel, VersionLabel })
            label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ThemeButton.Content = compact ? "◐" : "切換主題";
    }

    private void SourceSettings_Click(object sender, RoutedEventArgs e) => NavDevices.IsChecked = true;
    private void BackToMixer_Click(object sender, RoutedEventArgs e) => NavMixer.IsChecked = true;
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        NavSettings.IsChecked = true;
        HelpExpander.IsExpanded = true;
        HelpExpander.BringIntoView();
    }
    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        settings.Theme = UiPresentation.EffectiveTheme == "dark" ? "light" : "dark";
        UiPresentation.SetTheme(settings.Theme);
        remoteSignature = null;
        SaveSettings();
    }

    private void RefreshMixSummary()
    {
        if (SourceSummary == null || AdvancedSummary == null) return;
        SourceSummary.Text = LocalMode.IsChecked == true ? "本機歌曲" : ExternalMode.IsChecked == true ? "外部瀏覽器" : "內建伴奏視窗";
        AdvancedSummary.Text = $"噪音門{(MicGateEnabled.IsChecked == true ? "開啟" : "關閉")} · Key {(int)KeySlider.Value} · 偏移 {(int)MusicOffset.Value} ms";
    }
}
