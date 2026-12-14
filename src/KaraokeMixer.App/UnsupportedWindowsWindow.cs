using System.Windows;
using System.Windows.Controls;

namespace KaraokeMixer.App;

/// <summary>Advisory compatibility notice; closing it permits startup to continue.</summary>
public sealed class UnsupportedWindowsWindow : Window
{
    public UnsupportedWindowsWindow(string? detectedVersion)
    {
        Title = "Windows 相容性提醒";
        Width = 520; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = detectedVersion == null ? "無法確認 Windows 版本，仍可繼續使用" : "Windows 10 相容性提醒", FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "建議使用 Windows 11 x64。Windows 10 仍可啟動，但部分音訊擷取或播放器功能可能無法使用；實際相容性取決於系統與驅動。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 12) });
        panel.Children.Add(new TextBlock { Text = L.F("偵測到的系統版本：{0}", detectedVersion ?? L.T("未確認")), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "這只是提醒，關閉此視窗後會繼續啟動。遇到問題時，可在程式內附上診斷資訊回報。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
        panel.Children.Add(new TextBlock { Text = "現有設定、客服草稿及錄音會保留；程式不會自動升級 Windows 或安裝驅動。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        panel.Children.Add(new TextBlock { Text = PolicyWindow.Contact, TextWrapping = TextWrapping.Wrap });
        var close = new Button { Content = "繼續使用", MinWidth = 100, MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), IsDefault = true, IsCancel = true };
        close.Click += (_, _) => Close(); panel.Children.Add(close); Content = panel;
    }
}
