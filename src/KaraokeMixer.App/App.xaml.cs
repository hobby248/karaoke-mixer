using System.Configuration;
using System.Data;
using System.Windows;

namespace KaraokeMixer.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private Mutex? applicationLease;
    protected override void OnExit(ExitEventArgs e) { UpdateLease.Release(applicationLease); base.OnExit(e); }
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            // Off-screen smoke windows keep their deliberate position and dimensions.
            if (sender is Window window && window.Left > -10000) ResponsiveWindow.Apply(window);
        }));
        UiPresentation.Initialize(new UserSettings{Language="zh-TW",Theme="dark"});
        if (WindowsStartupPolicy.ShouldCheckCompatibility(e.Args))
        {
            WindowsVersionInfo? version = null;
            try
            {
                version = WindowsStartupPolicy.Detect();
            }
            catch (Exception)
            {
                // Detection is advisory: an unreadable version also cannot
                // prevent startup. The notice below reports it as unknown.
            }
            if (version is not { } detected || WindowsStartupPolicy.ShouldWarn(detected))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                // Dismissing this notice (button, Escape or X) always continues.
                // Explicit shutdown keeps closing the first window from exiting
                // before the main window is created.
                L.SetLanguage(null);
                new UnsupportedWindowsWindow(version?.ToString()).ShowDialog();
            }
        }
        if (e.Args.Length == 3 && e.Args[0] == "--video-smoke")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var video = new LocalVideoWindow(e.Args[1], () => null, () => 0) { ShowInTaskbar=false, ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000 };
            MainWindow=video;
            video.Loaded+=async (_,_) => { try { await video.RunSmokeAsync(e.Args[2]); video.Close(); Shutdown(0); } catch(Exception error) { System.IO.Directory.CreateDirectory(e.Args[2]);System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[2],"video-failure.txt"),error.ToString());video.Close();Shutdown(1); } };
            video.Show();return;
        }
        if (e.Args.Length == 4 && (e.Args[0] == "--apply-update" || e.Args[0] == "--recover-update" || e.Args[0] == "--update-smoke"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                if (e.Args[0] != "--recover-update") await UpdateInstaller.RunAsync(e.Args[1], e.Args[2], int.Parse(e.Args[3]), e.Args[0] != "--update-smoke");
                else await UpdateInstaller.RecoverAsync(e.Args[1], e.Args[2], int.Parse(e.Args[3]));
                Shutdown(0);
            }
            catch (Exception error)
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(e.Args[1])!, "update-failure.txt"), $"[{DateTimeOffset.Now:O}] {e.Args[0]}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
                if(e.Args[0] != "--update-smoke") UiMessage.Show("更新未完成，備份與記錄保留於：" + System.IO.Path.GetDirectoryName(e.Args[1]) + "\n" + error.Message, "K 歌更新"); Shutdown(1);
            }
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--update-verify")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                string root = System.IO.Path.GetFullPath(System.IO.Path.Combine(SettingsStore.Folder, "Updates")) + System.IO.Path.DirectorySeparatorChar;
                string ack = System.IO.Path.GetFullPath(e.Args[1]);
                if (!ack.StartsWith(root, StringComparison.OrdinalIgnoreCase) || System.IO.Path.GetFileName(ack) != "verified.txt") throw new InvalidOperationException("Invalid verification path");
                var verify = new MainWindow(true); verify.Close(); System.IO.File.WriteAllText(ack, UpdateService.CurrentVersion); Shutdown(0);
            }
            catch (Exception) { Shutdown(1); }
            return;
        }
        if (e.Args.Length == 2 && (e.Args[0] == "--browser-smoke" || e.Args[0] == "--youtube-smoke"))
        {
            StartBrowserSmoke(e.Args[1], e.Args[0] == "--youtube-smoke");
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--access-smoke")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var verify = new MainWindow(true) { ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000 };
            MainWindow = verify;
            verify.Loaded += async (_, _) =>
            {
                try { await verify.RunAccessSmokeAsync(e.Args[1]); Shutdown(0); }
                catch (Exception error)
                { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "access-failure.txt"), error.ToString()); verify.Close(); Shutdown(1); }
            };
            verify.Show(); return;
        }
        bool generationSmoke=e.Args.Length==2&&e.Args[0] is "--generation-smoke" or "--remote-smoke";
        bool smoke = generationSmoke || e.Args.Length == 2 && e.Args[0] == "--ui-smoke";
        if (!smoke)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                applicationLease = UpdateLease.TryAcquire(AppContext.BaseDirectory);
                if (applicationLease == null) { UiMessage.Show("此安裝目錄的混音台或更新程序已在執行。", "K 歌混音台"); Shutdown(0); return; }
                if (UpdateInstaller.FindPending(AppContext.BaseDirectory) is { } pending)
                {
                    var info = new System.Diagnostics.ProcessStartInfo(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(pending)!, "helper", UpdatePackage.Executable)) { UseShellExecute = false, CreateNoWindow = true };
                    foreach (string arg in new[] { "--recover-update", pending, UpdateInstaller.NormalizeInstall(AppContext.BaseDirectory), Environment.ProcessId.ToString() }) info.ArgumentList.Add(arg);
                    System.Diagnostics.Process.Start(info); Shutdown(0); return;
                }
                var settings = SettingsStore.Load();
                UiPresentation.Initialize(settings);
                if (settings.DisclaimerVersion != PolicyWindow.PolicyVersion && new PolicyWindow(settings, true).ShowDialog() != true) { Shutdown(0); return; }
                AutomaticErrors.Initialize();
                DispatcherUnhandledException += (_, _) => AutomaticErrors.Current?.Capture("crash");
                AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.IsTerminating) AutomaticErrors.Current?.Capture("crash"); };
            }
            catch (Exception error) { UiMessage.Show("程式狀態或設定無法安全讀取，請保留備份並聯絡作者。\n" + error.Message, "K 歌混音台"); Shutdown(1); return; }
            ShutdownMode = ShutdownMode.OnLastWindowClose;
        }
        var window = new MainWindow(smoke);
        MainWindow = window;
        if (smoke)
        {
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;
            window.Loaded += async (_, _) =>
            {
                try
                {
                    await Task.Delay(200);
                    if(generationSmoke)await window.RunGenerationSmokeAsync(e.Args[1],e.Args[0]=="--remote-smoke");else window.RunUiSmoke(e.Args[1]);
                    window.Close();
                    Shutdown(0);
                }
                catch (Exception error)
                {
                    System.IO.Directory.CreateDirectory(e.Args[1]);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "ui-failure.txt"), error.ToString());
                    Shutdown(1);
                }
            };
        }
        window.Show();
    }
    private void StartBrowserSmoke(string directory, bool online)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new AccompanimentWindow(Environment.GetEnvironmentVariable("KARAOKE_TEST_PROFILE") ?? System.IO.Path.Combine(directory, "profile"), "about:blank")
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000
        };
        MainWindow = window;
        window.Loaded += async (_, _) =>
        {
            try { await window.RunSmokeAsync(directory, online); window.Close(); Shutdown(0); }
            catch (Exception error)
            {
                System.IO.Directory.CreateDirectory(directory);
                System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "browser-failure.txt"), error.ToString());
                window.Close(); Shutdown(1);
            }
        };
        window.Show();
    }
}
