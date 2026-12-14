using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    internal async Task RunGenerationSmokeAsync(string directory,bool remoteFixture)
    {
        Directory.CreateDirectory(directory);L.CollectMissing=true;RunUiSmoke(directory);
        Width=1180;Height=900;BrowserMode.IsChecked=true;NavMixer.IsChecked=true;MainScroll.ScrollToTop();Title="K 歌混音台";
        var checks=new List<string>();
        foreach(string language in new[]{"zh-TW","zh-CN","en"})foreach(string theme in new[]{"dark","light"})
        {
            L.SetLanguage(language);UiPresentation.SetTheme(theme);await Task.Delay(40);UpdateLayout();
            if(Title!=L.T("K 歌混音台"))throw new InvalidOperationException("Window language did not refresh");
            if(StartButton.Content as string!=L.T("開始混音"))throw new InvalidOperationException("Action label did not refresh");
            double savedMonitorDb=MusicMonitorGain.Value;MusicMonitorGain.Value=0;
            if(MusicMonitorValue.Text!="0%")throw new InvalidOperationException("Percent silence label changed");
            MusicMonitorGain.Value=savedMonitorDb;
            AdvancedTuning.IsExpanded=true;MusicOffset.Value=150;
            MainScroll.ScrollToVerticalOffset(MusicOffset.TranslatePoint(new Point(), MainScroll).Y + MainScroll.VerticalOffset - 150);UpdateLayout();
            Snapshot(Path.Combine(directory,$"offset-{language}-{theme}.png"));
            MusicOffset.Value=0;AdvancedTuning.IsExpanded=false;MainScroll.ScrollToTop();
            Snapshot(Path.Combine(directory,$"main-{language}-{theme}.png"));
            foreach(var tab in new[]{NavDevices,NavRecordings,NavSettings})
            { tab.IsChecked=true;UpdateLayout();Snapshot(Path.Combine(directory,$"page-{tab.Tag}-{language}-{theme}.png")); }
            NavMixer.IsChecked=true;UpdateLayout();
            void Capture(Window dialog,string name)
            {
                dialog.Owner=this;dialog.ShowInTaskbar=false;dialog.ShowActivated=false;dialog.WindowStartupLocation=WindowStartupLocation.Manual;dialog.Left=-22000;dialog.Top=-22000;dialog.Show();dialog.UpdateLayout();UiSnapshot.Save((FrameworkElement)dialog.Content,dialog.Background,Path.Combine(directory,$"{name}-{language}-{theme}.png"));dialog.Close();
            }
            Capture(new PolicyWindow(new UserSettings(),false),"policy");Capture(new FeedbackWindow(configuration:SmokeConfig(),offline:true,storeFolder:Path.Combine(directory,"support")),"feedback");Capture(new ServicePrivacyWindow(SmokeConfig()),"privacy");Capture(new AppearanceWindow(new UserSettings(),()=>{},false),"appearance");Capture(new DriverSetupWindow(),"driver");Capture(new RemoteControlWindow(()=>null,_=>Task.CompletedTask,()=>Task.CompletedTask),"remote");
            checks.Add($"PASS {language}/{theme}: main, policy, feedback, privacy, appearance; live title and colors");
        }
        RunResponsiveSmoke(Path.Combine(directory,"responsive"));
        L.SetLanguage("zh-TW");UiPresentation.SetTheme("dark");
        File.WriteAllLines(Path.Combine(directory,"generation-checks.txt"),checks);
        File.WriteAllText(Path.Combine(directory,"missing-translations.json"),JsonSerializer.Serialize(L.Missing.Order().ToArray(),new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
        if(!remoteFixture)return;
        await StartRemoteAsync(new RemoteNetwork(IPAddress.Loopback,IPAddress.Parse("255.0.0.0"),"loopback fixture"));
        var pairing=new RemoteControlWindow(()=>remote,StartRemoteAsync,StopRemoteAsync){Owner=this,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-22000,Top=-22000};pairing.Show();pairing.UpdateLayout();UiSnapshot.Save((FrameworkElement)pairing.Content,pairing.Background,Path.Combine(directory,"remote-pairing.png"));pairing.Close();
        string ready=Path.Combine(directory,"remote-fixture.json"),commandFile=Path.Combine(directory,"fixture-command.txt");
        void Ready()=>File.WriteAllText(ready,JsonSerializer.Serialize(new{url=remote!.Address,code=remote.PairCode,pairToken=remote.PairToken}));
        Ready();
        try
        {
            for(int tick=0;tick<1500;tick++)
            {
                if(File.Exists(commandFile))
                {
                    string action=File.ReadAllText(commandFile).Trim();File.Delete(commandFile);
                    if(action=="stop")break;
                    if(action=="rotate"){remote!.RotatePair();Ready();}
                    if(action=="revoke"){remote!.Revoke();Ready();}
                    if(action=="desktop"){MicGain.Value=111;MusicOffset.Value=173;ApplyControls();}
                    Snapshot(Path.Combine(directory,"remote-desktop.png"));
                }
                await Task.Delay(200);
            }
        }
        finally{await StopRemoteAsync();}
    }
}
