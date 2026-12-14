using System.Globalization;
using System.Text;
using KaraokeMixer.Diagnostics;

namespace KaraokeMixer.App;

/// <summary>Human-readable previews of the explicitly typed diagnostic fields only.</summary>
public static class DiagnosticsText
{
    public static string Profile(EnvironmentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);var text=new StringBuilder();
        Line(text,"作業系統",profile.OsName switch{"Windows11"=>"Windows 11","Windows10"=>"Windows 10","WindowsServer"=>"Windows Server","Windows"=>"Windows",_=>Unknown()});
        Line(text,"Windows 發行版本",Value(profile.OsRelease));Line(text,"系統版本",Value(profile.OsVersion));Line(text,"完整組建編號",Value(profile.OsBuild));
        Line(text,"系統架構",Value(profile.OsArchitecture));Line(text,"程式架構",Value(profile.ProcessArchitecture));
        Line(text,"CPU 型號",Value(profile.CpuModel));Line(text,"實體核心數",Number(profile.PhysicalCores));Line(text,"邏輯處理器數",Number(profile.LogicalProcessors));
        Line(text,"實體記憶體總量",GiB(profile.TotalMemoryBytes));Line(text,"WebView2 版本",Value(profile.WebView2Version));Line(text,"程式版本",Value(profile.AppVersion));
        return text.ToString().TrimEnd();
    }

    public static string Snapshot(DiagnosticSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);var text=new StringBuilder();
        text.AppendLine(Profile(snapshot.Environment));text.AppendLine();
        Line(text,"擷取時間",snapshot.CapturedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz",CultureInfo.CurrentCulture));
        Line(text,"目前可用記憶體",GiB(snapshot.AvailableMemoryBytes));Line(text,"本程式工作集",MiB(snapshot.ProcessWorkingSetBytes));Line(text,"本程式 CPU 使用率",Percent(snapshot.ProcessCpuPercent));
        text.AppendLine(L.T("CPU 為約 250 ms 的本程式取樣；不是全機負載或持續監控。"));text.AppendLine();
        if(snapshot.Audio is {} audio)
        {
            Line(text,"伴奏來源",Source(audio.Source));Line(text,"相容模式",YesNo(audio.CompatibilityMode));Line(text,"升降 Key",L.F("{0:+0;-0;0} 半音",audio.Key));
            Line(text,"麥克風音量",Percent(audio.MicGain));Line(text,"麥克風額外增益",$"+{audio.MicBoostDb:0.#} dB");Line(text,"伴奏音量",Percent(audio.MusicGain));Line(text,"伴奏監聽音量",Percent(audio.MusicMonitorGain));
            Line(text,"總輸出音量",Percent(audio.MasterGain));Line(text,"回音比例",Percent(audio.Echo));
            Line(text,"麥克風靜音",YesNo(audio.MicMuted));Line(text,"伴奏靜音",YesNo(audio.MusicMuted));Line(text,"監聽我的人聲",YesNo(audio.MonitorMic));Line(text,"正在錄音",YesNo(audio.Recording));text.AppendLine();
            Line(text,"本程式混音格式",L.F("{0} Hz／{1} 位元浮點／{2} 聲道",audio.MixSampleRate,audio.MixBitsPerSample,audio.MixChannels));
            Line(text,"設定的輸出延遲",L.F("{0} ms",audio.OutputLatencyMilliseconds));
            text.AppendLine(L.T("混音引擎格式與實體音效裝置格式分開列出；設定延遲不代表實測往返延遲。"));text.AppendLine();
            Device(text,"麥克風裝置",audio.Microphone);Device(text,"混音輸出裝置",audio.Output);Device(text,"監聽裝置",audio.Monitor);
            Line(text,"瀏覽器輸入緩衝",Counters(audio.BrowserUnderruns,audio.BrowserOverruns));
            Line(text,"麥克風輸入緩衝",Counters(audio.MicrophoneUnderruns,audio.MicrophoneOverruns));
            Line(text,"監聽輸出緩衝",Counters(audio.MonitorUnderruns,audio.MonitorOverruns));
            text.AppendLine(L.T("這些是本程式的緩衝計數，不能判定為 VB-CABLE 丟包或故障原因。"));
            Line(text,"近期分類錯誤碼",audio.RecentErrorCodes is {Length:>0}?string.Join(", ",audio.RecentErrorCodes):L.T("無"));
        }
        else Line(text,"音訊狀態",Unknown());
        text.AppendLine();
        Line(text,"Discord 音訊子系統（手動填寫）",Discord(snapshot.DiscordSubsystem));
        Line(text,"Discord 噪音抑制（手動填寫）",Discord(snapshot.DiscordNoiseSuppression));
        Line(text,"Discord 自動增益（手動填寫）",Discord(snapshot.DiscordAutoGain));
        Line(text,"使用者觀察（手動填寫）",LossObservation(snapshot.VbCableLossNotes));
        return text.ToString().TrimEnd();
    }

    private static void Device(StringBuilder text,string caption,DiagnosticDevice? device)
    {
        Line(text,caption,device is null?Unknown():Value(device.Name));
        if(device!=null)
        {
            text.Append("  ");Line(text,"裝置格式",L.F("{0} Hz／{1} 位元／{2} 聲道",Number(device.SampleRate),Number(device.BitsPerSample),Number(device.Channels)));
            text.Append("  ");Line(text,"驅動程式版本",Value(device.DriverVersion));
        }
    }
    private static void Line(StringBuilder text,string caption,string value)=>text.Append(L.T(caption)).Append(": ").AppendLine(value);
    private static string Unknown()=>L.T("未知");
    private static string Value(string? value)=>string.IsNullOrWhiteSpace(value)||value.Equals("unknown",StringComparison.OrdinalIgnoreCase)?Unknown():value;
    private static string Number(long? value)=>value?.ToString(CultureInfo.CurrentCulture)??Unknown();
    private static string Percent(double? value)=>value is {} number&&double.IsFinite(number)?L.F("{0:0.##}%",number):Unknown();
    private static string GiB(long? value)=>value is {} number?L.F("{0:0.##} GiB",number/1073741824d):Unknown();
    private static string MiB(long? value)=>value is {} number?L.F("{0:0.##} MiB",number/1048576d):Unknown();
    private static string YesNo(bool value)=>L.T(value?"是":"否");
    private static string Counters(long? underruns,long? overruns)=>L.F("讀取不足 {0}；寫入溢位 {1}",Number(underruns),Number(overruns));
    private static string Source(string? value)=>L.T(value switch{"idle"=>"尚未混音","local"=>"本機媒體","browser"=>"內建瀏覽器","external"=>"外部瀏覽器",_=>"未知"});
    private static string Discord(string? value)=>L.T(value switch{"standard"=>"標準","legacy"=>"舊版","on"=>"開","off"=>"關",_=>"未知"});
    private static string LossObservation(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return L.T("未填寫");
        // Manual observation is plain text, never interpreted as markup or inferred from counters.
        return new string(value.Where(x=>!char.IsControl(x)||x is '\r' or '\n' or '\t').Take(500).ToArray());
    }
}
