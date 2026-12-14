using System.Windows;
using System.Windows.Controls;

namespace KaraokeMixer.App;

public sealed class UpdateChannelWindow : Window
{
    public UpdateChannelWindow(UserSettings settings)
    {
        Title = "更新頻道"; Width = 520; Height = 420; MinWidth = 340; MinHeight = 280; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(22) }; Content = root;
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) }; DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        var apply = new Button { Content = "套用並檢查更新", IsDefault = true, MinHeight = 36, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(4) };
        var cancel = new Button { Content = "取消", IsCancel = true, MinHeight = 36, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(4) }; actions.Children.Add(apply); actions.Children.Add(cancel);
        var body = new StackPanel(); root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        body.Children.Add(new TextBlock { Text = "選擇要接收的更新版本", FontSize = 20, Margin = new Thickness(0, 0, 0, 18), TextWrapping = TextWrapping.Wrap });
        var stable = new RadioButton { Content = "正式版（建議）", GroupName = "UpdateChannel", IsChecked = settings.UpdateChannel != "preview", Margin = new Thickness(0, 0, 0, 6) };
        var preview = new RadioButton { Content = "測試版", GroupName = "UpdateChannel", IsChecked = settings.UpdateChannel == "preview", Margin = new Thickness(0, 18, 0, 6) };
        body.Children.Add(stable); body.Children.Add(new TextBlock { Text = "只接收正式發布的更新。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 0, 0, 0) });
        body.Children.Add(preview); body.Children.Add(new TextBlock { Text = "接收較新的測試版與正式版。測試版可能仍有問題；切回正式版不會自動降版。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 0, 0, 0) });
        body.Children.Add(new TextBlock { Text = "每次安裝前仍會詢問，混音或錄音時不會更新。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 20, 0, 0) });
        apply.Click += (_, _) => { settings.UpdateChannel = preview.IsChecked == true ? "preview" : "stable"; DialogResult = true; };
        ResponsiveWindow.Apply(this);
    }
}
