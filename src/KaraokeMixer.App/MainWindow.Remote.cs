using System.Windows;

namespace KaraokeMixer.App;

public partial class MainWindow
{
    private RemoteControlServer? remote;
    private RemoteControlWindow? remoteWindow;
    private string? remoteSignature;private long remoteRevision;
    private bool preferencesOpen;
    private static double InputDb(float peak) => float.IsFinite(peak) && peak > 0 ? Math.Clamp(20 * Math.Log10(peak), -100, 12) : -100;
    private void Appearance_Click(object sender,RoutedEventArgs e)
    {
        preferencesOpen=true;
        try{new AppearanceWindow(settings,()=>{remoteSignature=null;},!smoke){Owner=this}.ShowDialog();}
        finally{preferencesOpen=false;}
    }
    private void Remote_Click(object sender,RoutedEventArgs e)
    {
        if(remoteWindow!=null){remoteWindow.Activate();return;}
        remoteWindow=new RemoteControlWindow(()=>remote,StartRemoteAsync,StopRemoteAsync){Owner=this};remoteWindow.Closed+=(_,_)=>remoteWindow=null;remoteWindow.Show();
    }
    private async Task StartRemoteAsync(RemoteNetwork network)
    {
        if(remote!=null || accessBlocked)return;
        var server=new RemoteControlServer(network,()=>Dispatcher.InvokeAsync(GetRemoteState).Task,command=>Dispatcher.InvokeAsync(()=>ApplyRemoteAsync(command)).Task.Unwrap());
        try{await server.StartAsync();if(closing){await server.DisposeAsync();return;}remote=server;RemoteButton.Content="手機遙控（已啟用）";}catch{await server.DisposeAsync();throw;}
    }
    private async Task StopRemoteAsync(){var previous=remote;remote=null;RemoteButton.Content="手機遙控";if(previous!=null)await previous.DisposeAsync();}
    private RemoteState GetRemoteState()
    {
        bool running=engine?.Running==true,recording=engine?.Recording!=null,busy=starting||updating||finishingRecording||closing||preferencesOpen||accessBlocked;
        bool canPlay=running&&engine?.Song!=null&&!choirOwnsPlayback;
        string signature=string.Join('|',L.Language,UiPresentation.EffectiveTheme,running,recording,busy,LocalMode.IsChecked,canPlay,MicGain.Value,MicBoost.Value,MicGateEnabled.IsChecked,MicGateThreshold.Value,MusicGain.Value,MusicOffset.Value,MusicMonitorGain.Value,MusicMonitorGain.IsEnabled,MasterGain.Value,EchoAmount.Value,KeySlider.Value,MicMute.IsChecked,MusicMute.IsChecked,MonitorMic.IsChecked,engine?.Song?.IsPlaying,KeySlider.IsEnabled,MonitorMic.IsEnabled);
        if(signature!=remoteSignature){remoteSignature=signature;remoteRevision++;}
        return new(remoteRevision,L.Language,UiPresentation.EffectiveTheme,running,recording,busy,LocalMode.IsChecked==true,canPlay,engine?.Song?.Position.TotalSeconds??0,engine?.Song?.Duration.TotalSeconds??0,MicGain.Value,MusicGain.Value,MasterGain.Value,EchoAmount.Value,(int)KeySlider.Value,MicMute.IsChecked==true,MusicMute.IsChecked==true,MonitorMic.IsChecked==true,engine?.Recording?.Duration.TotalSeconds??0,KeySlider.IsEnabled,MonitorMic.IsEnabled,MusicMonitorGain.Value,MusicMonitorGain.IsEnabled,MicBoost.Value,MicGateEnabled.IsChecked==true,MicGateThreshold.Value,engine?.Mixer?.MicGateOpen??false,InputDb(engine?.Mixer?.MicInputPeak??0),(int)MusicOffset.Value);
    }
    private async Task<RemoteState> ApplyRemoteAsync(RemoteCommand command)
    {
        var state=GetRemoteState();if(command.ExpectedRevision!=state.Revision||state.Busy)throw new RemoteConflictException();
        double Number()=>command.Value.GetDouble();bool Boolean()=>command.Value.GetBoolean();
        switch(command.Action)
        {
            case "micGain":MicGain.Value=Number();break;
            case "micBoostDb":MicBoost.Value=Number();break;
            case "micGateEnabled":MicGateEnabled.IsChecked=Boolean();break;
            case "micGateThresholdDb":MicGateThreshold.Value=Number();break;
            case "musicGain":MusicGain.Value=Number();break;
            case "musicMonitorGain":if(!MusicMonitorGain.IsEnabled)throw new RemoteConflictException();MusicMonitorGain.Value=Number();break;
            case "musicOffsetMs":MusicOffset.Value=Number();break;
            case "masterGain":MasterGain.Value=Number();break;
            case "echo":EchoAmount.Value=Number();break;
            case "key":if(!KeySlider.IsEnabled)throw new RemoteConflictException();KeySlider.Value=Number();break;
            case "micMute":MicMute.IsChecked=Boolean();break;
            case "musicMute":MusicMute.IsChecked=Boolean();break;
            case "monitorMic":if(!MonitorMic.IsEnabled)throw new RemoteConflictException();MonitorMic.IsChecked=Boolean();break;
            case "language":settings.Language=command.Value.GetString();L.SetLanguage(settings.Language);break;
            case "theme":settings.Theme=command.Value.GetString()!;UiPresentation.SetTheme(settings.Theme);break;
            case "play":if(!state.CanPlay)throw new RemoteConflictException();engine!.Song!.Play();break;
            case "pause":if(!state.CanPlay)throw new RemoteConflictException();engine!.Song!.Pause();break;
            case "rewind":if(!state.CanPlay)throw new RemoteConflictException();engine!.Song!.Seek(TimeSpan.Zero);break;
            case "seek":if(!state.CanPlay||Number()>state.Duration)throw new RemoteConflictException();engine!.Song!.Seek(TimeSpan.FromSeconds(Number()));break;
            case "recordStart":if(!state.Running||state.Recording)throw new RemoteConflictException();await RecordAsync(false);if(engine?.Recording==null)throw new RemoteConflictException();break;
            case "recordStop":if(!state.Recording)throw new RemoteConflictException();await RecordAsync(false);if(engine?.Recording!=null)throw new RemoteConflictException();break;
            default:throw new RemoteConflictException();
        }
        ApplyControls();SaveSettings();remoteSignature=null;return GetRemoteState();
    }
}
