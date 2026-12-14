using System.Windows;
using KaraokeMixer.Audio;
using KaraokeMixer.Diagnostics;
using NAudio.Wave;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private const int EnvironmentNoticeVersion=1;
    private bool environmentStartupQueued;
    private Task environmentTask=Task.CompletedTask;
    private CancellationTokenSource? environmentRefresh;
    private EnvironmentSettingsWindow? environmentWindow;
    private readonly Queue<string> diagnosticErrors=new();
    private bool EnvironmentEnabled=>settings.EnvironmentConsent&&settings.EnvironmentPolicyVersion==EnvironmentNoticeVersion;

    private void RecordDiagnosticError(string code)
    {
        if(code is not("audio_error" or "record_error" or "media_error" or "update_error"))return;
        AutomaticErrors.Current?.Capture(code[..^6]);
        if(diagnosticErrors.Count>=16)diagnosticErrors.Dequeue();diagnosticErrors.Enqueue(code);
    }
    private void QueueEnvironmentRefresh()
    {
        if(smoke||!EnvironmentEnabled||!environmentTask.IsCompleted)return;
        environmentRefresh?.Dispose();environmentRefresh=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        environmentTask=PublishEnvironmentQuietlyAsync(environmentRefresh.Token);
    }
    private async Task PublishEnvironmentQuietlyAsync(CancellationToken token)
    {
        try{await PublishEnvironmentAsync(token);}catch(OperationCanceledException){}catch(Exception){/* Optional diagnostics never interrupts singing or retries silently. */}
    }
    private async Task PublishEnvironmentAsync(CancellationToken token)
    {
        if(!EnvironmentEnabled||smoke)return;
        var profile=await EnvironmentCollector.CollectAsync(UpdateService.CurrentVersion,token);
        if(!EnvironmentEnabled)return;
        var config=UsageConfiguration.Load()??throw new InvalidOperationException("診斷服務尚未設定。");
        var owner=clientIdentity??=ClientIdentityStore.LoadOrCreate();
        using var service=new SupportClient(config,owner);
        await service.UploadEnvironmentAsync(new(Guid.NewGuid(),true,profile),token);
    }
    private async Task ApplyEnvironmentConsentAsync(bool enabled,CancellationToken token)
    {
        bool old=settings.EnvironmentConsent;int oldVersion=settings.EnvironmentPolicyVersion;
        settings.EnvironmentConsent=enabled;settings.EnvironmentPolicyVersion=EnvironmentNoticeVersion;
        try{SettingsStore.Save(settings);}catch{settings.EnvironmentConsent=old;settings.EnvironmentPolicyVersion=oldVersion;throw;}
        if(!enabled)environmentRefresh?.Cancel();
        try{await environmentTask;}catch(Exception){/* A prior failure must not prevent withdrawal or deletion. */}
        if(enabled)
        {
            environmentRefresh?.Dispose();environmentRefresh=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            environmentTask=PublishEnvironmentAsync(environmentRefresh.Token);await environmentTask;
        }
    }
    private async Task ClearEnvironmentAsync(CancellationToken token)
    {
        await ApplyEnvironmentConsentAsync(false,token);
        var config=UsageConfiguration.Load()??throw new InvalidOperationException("診斷服務尚未設定。");
        var owner=clientIdentity??=ClientIdentityStore.LoadOrCreate();
        using var service=new SupportClient(config,owner);await service.DeleteEnvironmentAsync(token);
    }
    private void Environment_Click(object sender,RoutedEventArgs e)
    {
        if(accessBlocked)return;
        environmentWindow=new EnvironmentSettingsWindow(EnvironmentEnabled,
            token=>EnvironmentCollector.CollectAsync(UpdateService.CurrentVersion,token),
            ApplyEnvironmentConsentAsync,ClearEnvironmentAsync,()=>EnvironmentEnabled){Owner=this};
        try{environmentWindow.ShowDialog();}finally{environmentWindow=null;}
    }
    private async Task<DiagnosticSnapshot> CaptureDiagnosticAsync(CancellationToken token)
    {
        var runtime=engine?.Diagnostics();
        DiagnosticDevice? Device(AudioDevice? device,WaveFormat? format)=>device==null||string.IsNullOrEmpty(device.Id)?null:
            new(device.Name.Length<=240?device.Name:device.Name[..240],format?.SampleRate,format?.BitsPerSample,format?.Channels,null);
        string source=engine?.Running!=true?"idle":LocalMode.IsChecked==true?"local":BrowserMode.IsChecked==true?"browser":"external";
        var audio=new AudioDiagnosticSnapshot(source,browserPcmMode,(int)KeySlider.Value,MicGain.Value,
            MusicGain.Value,MusicMonitorGain.Value,MasterGain.Value,EchoAmount.Value,
            engine?.Controls.MicMuted??false,engine?.Controls.MusicMuted??false,MonitorMic.IsChecked==true,engine?.Recording!=null,
            Device(MicBox.SelectedItem as AudioDevice,runtime?.Microphone),Device(OutputBox.SelectedItem as AudioDevice,runtime?.Output),
            Device(MonitorBox.SelectedItem as AudioDevice,runtime?.Monitor),runtime?.BrowserUnderruns,runtime?.BrowserOverruns,
            runtime?.MicrophoneUnderruns,runtime?.MicrophoneOverruns,runtime?.MonitorUnderruns,runtime?.MonitorOverruns,diagnosticErrors.ToArray(),MicBoostDb:MicBoost.Value);
        var profile=await EnvironmentCollector.CollectAsync(UpdateService.CurrentVersion,token);
        return await EnvironmentCollector.CaptureRuntimeAsync(profile,audio,token);
    }
}
