using System.IO;
using System.Text.Json;

namespace KaraokeMixer.App;

public sealed class UserSettings
{
    public string? Language { get; set; }
    public string Theme { get; set; } = "dark";
    public string? MicrophoneId { get; set; }
    public string? OutputId { get; set; }
    public string? MonitorId { get; set; }
    public bool LocalSource { get; set; }
    public bool UseAccompanimentWindow { get; set; } = true;
    public string? SongPath { get; set; }
    public double MicGain { get; set; } = 100;
    public double MicBoostDb { get; set; }
    public bool MicGateEnabled { get; set; }
    public double MicGateThresholdDb { get; set; } = -45;
    public double MusicGain { get; set; } = 70;
    public double? MusicMonitorGain { get; set; }
    public int MusicOffsetMs { get; set; }
    public double MasterGain { get; set; } = 80;
    public double Echo { get; set; }
    public int ReverbPreset { get; set; }
    public int ReverbStrength { get; set; } = 30;
    public int MusicReverbPreset { get; set; }
    public int MusicReverbStrength { get; set; } = 20;
    public bool MonitorMic { get; set; }
    public int DisclaimerVersion { get; set; }
    public bool CheckUpdates { get; set; }
    public string UpdateChannel { get; set; } = "stable";
    public bool UsageConsent { get; set; }
    public string? UsagePolicyId { get; set; }
    public bool EnvironmentConsent { get; set; }
    public int EnvironmentPolicyVersion { get; set; }
    public string? RecordingFolder { get; set; }
    public int Key { get; set; }
}

public static class SettingsStore
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KaraokeMixer-Community");
    public static UserSettings Load(string? folder = null)
    {
        string path = Path.Combine(folder ?? Folder, "settings.json");
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) ?? throw new InvalidDataException("設定檔為空。"); }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            string corrupt = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
            File.Copy(path, corrupt, false);
            if (!File.Exists(path + ".bak")) throw;
            var restored = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path + ".bak")) ?? throw new InvalidDataException("備份設定檔為空。");
            File.Copy(path + ".bak", path, true);
            return restored;
        }
    }
    public static void Save(UserSettings settings, string? folder = null)
    {
        Directory.CreateDirectory(folder ?? Folder);
        string path = Path.Combine(folder ?? Folder, "settings.json");
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, settings, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(pending, path, path + ".bak");
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}
