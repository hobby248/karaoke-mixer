using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KaraokeMixer.Audio;

namespace KaraokeMixer.App;

public sealed class LocalVideoWindow : Window
{
    private readonly MediaElement video = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, IsMuted = true, Volume = 0, Stretch = Stretch.Uniform };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private bool ready, fullscreen;
    private WindowState oldState;
    internal async Task RunSmokeAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        for(int i=0;i<100 && !ready;i++) await Task.Delay(100);
        if (!ready || video.NaturalVideoWidth <= 0 || !video.IsMuted || video.Volume != 0) throw new InvalidOperationException("Video failed to open silently");
        video.Position = TimeSpan.FromSeconds(1);
        await Task.Delay(500);
        File.WriteAllText(Path.Combine(directory,"video-checks.txt"),$"PASS MP4 video decoded: {video.NaturalVideoWidth}x{video.NaturalVideoHeight}\nPASS visual player is muted; desktop mix owns audio\n");
        UiSnapshot.Save((FrameworkElement)Content,Background,Path.Combine(directory,"video.png"));
    }
    public LocalVideoWindow(string path, Func<SongSource?> song, Func<int> key)
    {
        Title = "本機畫面與歌詞 — " + System.IO.Path.GetFileName(path);
        Width = 960; Height = 620; Background = Brushes.Black; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel(); Content = root;
        var help = new TextBlock { Text = "影片聲音由混音台處理；此視窗只顯示畫面。F11 全螢幕、Esc 返回。", Foreground = Brushes.White, Background = Brushes.Black, Padding = new Thickness(12) };
        var footer = new StackPanel(); footer.Children.Add(help);
        var syncText=new TextBlock{Text="畫面同步微調：80 ms（正值延後畫面）",Foreground=Brushes.White,Margin=new Thickness(12,0,12,0)};
        var sync=new Slider{Minimum=-500,Maximum=500,Value=80,TickFrequency=10,IsSnapToTickEnabled=true,Margin=new Thickness(12,4,12,12)};
        sync.ValueChanged+=(_,_)=>syncText.Text=$"畫面同步微調：{sync.Value:0} ms（正值延後畫面）";
        footer.Children.Add(syncText);footer.Children.Add(sync);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer); root.Children.Add(video);
        video.MediaOpened += (_, _) => { ready = true; video.Pause(); Sync(); };
        video.MediaFailed += (_, e) => help.Text = "影片無法顯示；音訊仍由混音台播放。可能缺少 Windows 支援的影像編碼：" + e.ErrorException.Message;
        void Sync()
        {
            if (!ready || song() is not { } track) return;
            TimeSpan target = track.Position - TimeSpan.FromSeconds(sync.Value / 1000 + (key() == 0 ? 0 : track.PitchLatency));
            if (target < TimeSpan.Zero) target = TimeSpan.Zero;
            if (Math.Abs((video.Position - target).TotalMilliseconds) > 120) video.Position = target;
            if (track.IsPlaying) video.Play(); else video.Pause();
        }
        clock.Tick += (_, _) => Sync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F11 && (e.Key != Key.Escape || !fullscreen)) return;
            fullscreen = !fullscreen;
            if (fullscreen) { oldState = WindowState; WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized; }
            else { WindowState = WindowState.Normal; WindowStyle = WindowStyle.SingleBorderWindow; WindowState = oldState; }
            footer.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible; e.Handled = true;
        };
        Loaded += (_, _) => { video.Source = new Uri(path); video.Play(); clock.Start(); };
        Closed += (_, _) => { clock.Stop(); video.Stop(); video.Close(); };
    }
}
