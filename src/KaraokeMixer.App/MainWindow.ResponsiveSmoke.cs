using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    internal void RunResponsiveSmoke(string directory)
    {
        Directory.CreateDirectory(directory); var checks = new List<string>();
        string beforeLanguage = L.Language, beforeTheme = UiPresentation.ThemeMode;
        double beforeWidth = Width, beforeHeight = Height, beforeMinWidth = MinWidth, beforeMinHeight = MinHeight;
        void Assert(bool condition, string name) { if (!condition) throw new InvalidOperationException("Responsive smoke failed: " + name); checks.Add("PASS " + name); }
        try
        {
            ResponsiveWindow.Apply(this); MinWidth = 0; MinHeight = 0;
            foreach (string language in new[] { "zh-TW", "zh-CN", "en" }) foreach (string theme in new[] { "light", "dark" })
            {
                L.SetLanguage(language); UiPresentation.SetTheme(theme);
                foreach (var size in new[] { (Width:1024d, Height:768d, Columns:2, Name:"1024x768"), (Width:800d, Height:600d, Columns:2, Name:"800x600"), (Width:533d, Height:400d, Columns:1, Name:"800x600-at-150percent-available-DIP") })
                {
                    Width = size.Width; Height = size.Height; MainScroll.ScrollToTop(); UpdateLayout();
                    Assert(StartButton.ActualHeight >= 32 && StopButton.ActualHeight >= 32, $"{language}/{theme}/{size.Name}: touch targets");
                    Assert(MixerColumns.CurrentColumns == size.Columns, $"{language}/{theme}/{size.Name}: mixer cards reflow");
                    Assert(MainScroll.ViewportHeight > 35 && MainScroll.ExtentWidth <= MainScroll.ViewportWidth + 1, $"{language}/{theme}/{size.Name}: usable vertical scroll without horizontal scroll");
                    var root = (FrameworkElement)Content;
                    Point start = StartButton.TranslatePoint(new Point(), root), stop = StopButton.TranslatePoint(new Point(), root);
                    Assert(start.X >= 0 && start.Y >= 0 && start.X + StartButton.ActualWidth <= root.ActualWidth + 1 && start.Y + StartButton.ActualHeight <= root.ActualHeight + 1 && stop.X + StopButton.ActualWidth <= root.ActualWidth + 1, $"{language}/{theme}/{size.Name}: start/stop stay reachable");
                    UiSnapshot.Save(root, Background, Path.Combine(directory, $"responsive-{size.Name}-{language}-{theme}.png"));
                    foreach(var tab in new[]{NavDevices,NavRecordings,NavSettings})
                    {
                        tab.IsChecked=true;UpdateLayout();
                        Assert(MainScroll.ExtentWidth <= MainScroll.ViewportWidth + 1, $"{language}/{theme}/{size.Name}/{tab.Tag}: no horizontal overflow");
                    }
                    NavMixer.IsChecked=true;AdvancedTuning.IsExpanded=true;UpdateLayout();
                    Assert(MainScroll.ExtentWidth <= MainScroll.ViewportWidth + 1, $"{language}/{theme}/{size.Name}: expanded tuning remains scrollable");
                    AdvancedTuning.IsExpanded=false;UpdateLayout();
                }
                var settings = new UserSettings { UpdateChannel = "stable" };
                var dialog = new UpdateChannelWindow(settings) { Owner = this, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000, Width = 440, Height = 340 };
                dialog.Show(); dialog.UpdateLayout(); UiSnapshot.Save((FrameworkElement)dialog.Content, dialog.Background, Path.Combine(directory, $"update-channel-{language}-{theme}.png"));
                Assert(dialog.Title == L.T("更新頻道") && ResponsiveElements(dialog).OfType<RadioButton>().Any(radio => radio.Content as string == L.T("測試版")), $"{language}/{theme}: update dialog translated");
                ResponsiveElements(dialog).OfType<RadioButton>().Single(radio => radio.Content as string == L.T("測試版")).IsChecked = true;
                dialog.Close(); Assert(settings.UpdateChannel == "stable", $"{language}/{theme}: cancel leaves channel unchanged");
            }
            var applySettings = new UserSettings { UpdateChannel = "stable" };
            var applyDialog = new UpdateChannelWindow(applySettings) { Owner = this, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000 };
            applyDialog.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                ResponsiveElements(applyDialog).OfType<RadioButton>().Single(radio => radio.Content as string == L.T("測試版")).IsChecked = true;
                ResponsiveElements(applyDialog).OfType<Button>().Single(button => button.Content as string == L.T("套用並檢查更新")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Assert(applyDialog.ShowDialog() == true && applySettings.UpdateChannel == "preview", "explicit apply changes only the supplied in-memory settings");
            File.WriteAllLines(Path.Combine(directory, "responsive-checks.txt"), checks);
        }
        finally
        {
            MinWidth = beforeMinWidth; MinHeight = beforeMinHeight; Width = beforeWidth; Height = beforeHeight;
            L.SetLanguage(beforeLanguage); UiPresentation.SetTheme(beforeTheme); MainScroll.ScrollToTop();
        }
    }
    private static IEnumerable<DependencyObject> ResponsiveElements(DependencyObject root)
    {
        yield return root; if (root is not Visual) yield break;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in ResponsiveElements(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
}
