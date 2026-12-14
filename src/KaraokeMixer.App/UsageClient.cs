using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace KaraokeMixer.App;

public sealed record UsageConfiguration(string Endpoint, string Operator, string Region, int RetentionDays, string PrivacyUrl, string Contact, int FeedbackRetentionDays = 90, bool FeedbackEnabled = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string PolicyId => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
    [System.Text.Json.Serialization.JsonIgnore]
    public string Notice => $"統計營運者：{Operator}；後台處理與儲存地區：{Region}；保存：{RetentionDays} 天。\n聯絡：{Contact}\n傳送目的：改善相容性及功能。資料由上述營運者接收，連線使用 HTTPS。\n完整隱私告知可在本程式內閱讀。";
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri FeedbackEndpoint => new UriBuilder(Endpoint){Path="/api/feedback",Query="",Fragment=""}.Uri;
    public static UsageConfiguration? Load(string? configurationPath = null)
    {
        try
        {
            string path = configurationPath ?? Path.Combine(AppContext.BaseDirectory, "usage-service.json");
            UsageConfiguration? c;
            if (File.Exists(path)) c = JsonSerializer.Deserialize<UsageConfiguration>(File.ReadAllText(path));
            else
            {
                if (configurationPath != null) return null;
                using var bundled = typeof(UsageConfiguration).Assembly.GetManifestResourceStream("KaraokeMixer.UsageService.Default.json");
                if (bundled == null) return null;
                c = JsonSerializer.Deserialize<UsageConfiguration>(bundled);
            }
            if (c == null || string.IsNullOrWhiteSpace(c.Operator) || string.IsNullOrWhiteSpace(c.Region) || string.IsNullOrWhiteSpace(c.Contact) || c.RetentionDays is < 1 or > 365 || c.FeedbackRetentionDays is < 1 or > 365) return null;
            if(new[]{c.Endpoint,c.Operator,c.Region,c.Contact,c.PrivacyUrl}.Any(x=>x.Contains("請填") || x.Contains("CHANGE_ME",StringComparison.OrdinalIgnoreCase) || x.Contains("YOUR-REAL-HOST",StringComparison.OrdinalIgnoreCase)))return null;
            if (!Uri.TryCreate(c.Endpoint, UriKind.Absolute, out var e) || e.Scheme != "https" || e.UserInfo.Length != 0 || e.AbsolutePath != "/api/usage") return null;
            if (!Uri.TryCreate(c.PrivacyUrl, UriKind.Absolute, out var p) || p.Scheme != "https" || p.UserInfo.Length != 0) return null;
            return c;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>Strict event allowlist. No raw exception messages, content or stable user identifier.</summary>
public sealed class UsageClient : IDisposable
{
    private static readonly HashSet<string> allowed = ["session", "mix", "local", "browser", "external", "record", "key", "audio_error", "record_error", "media_error", "update_error"];
    private readonly Dictionary<string, int> counts = new();
    private readonly UserSettings settings;
    private readonly UsageConfiguration? configuration;
    private readonly DateTime started = DateTime.UtcNow;
    private readonly string queueFolder;
    private bool sending;
    private readonly CancellationTokenSource cancellation = new();
    public bool Enabled => configuration != null && settings.UsageConsent && settings.UsagePolicyId == configuration.PolicyId;
    public UsageClient(UserSettings settings, bool countSession = true, string? queueFolder = null, UsageConfiguration? configuration = null)
    {
        this.queueFolder = queueFolder ?? Path.Combine(SettingsStore.Folder, "UsageQueue");
        this.settings = settings; this.configuration = configuration ?? UsageConfiguration.Load();
        if (!Enabled) ClearQueue();
        else
        {
            string policy = Path.Combine(this.queueFolder,"policy-id.txt");
            if (!File.Exists(policy) || File.ReadAllText(policy) != this.configuration!.PolicyId) ClearQueue();
            Directory.CreateDirectory(this.queueFolder);File.WriteAllText(policy,this.configuration!.PolicyId);
        }
        if (countSession) Count("session");
    }
    public void Count(string name) { if (Enabled && allowed.Contains(name)) counts[name] = Math.Min(100000, counts.GetValueOrDefault(name) + 1); }
    public void Save()
    {
        if (!Enabled) { ClearQueue(); return; }
        Directory.CreateDirectory(queueFolder);
        if (Directory.EnumerateFiles(queueFolder, "*.json").Count() >= 100) return;
        var payload = new { Id = Guid.NewGuid(), Day = DateTime.UtcNow.ToString("yyyy-MM-dd"), Version = typeof(UsageClient).Assembly.GetName().Version?.ToString(3), Minutes = Math.Min(1440, (int)(DateTime.UtcNow - started).TotalMinutes), Counts = counts };
        string target = Path.Combine(queueFolder, payload.Id + ".json");
        File.WriteAllText(target + ".tmp", JsonSerializer.Serialize(payload)); File.Move(target + ".tmp", target);
        counts.Clear();
    }
    public async Task SendAsync()
    {
        if (!Enabled || sending || !Directory.Exists(queueFolder)) return;
        sending = true;
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
            foreach (string path in Directory.EnumerateFiles(queueFolder, "*.json").Take(10))
            {
                if (!Enabled) break;
                using var body = new StringContent(await File.ReadAllTextAsync(path), System.Text.Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(configuration!.Endpoint, body, cancellation.Token);
                if (!response.IsSuccessStatusCode) break;
                File.Delete(path);
            }
        }
        catch (Exception) { /* Retain bounded local queue for the next voluntary transmission. */ }
        finally { sending = false; }
    }
    public void ClearQueue()
    {
        counts.Clear();
        if (!Directory.Exists(queueFolder)) return;
        foreach (string file in Directory.EnumerateFiles(queueFolder, "*.json*")) { try { File.Delete(file); } catch (Exception error) when(error is IOException or UnauthorizedAccessException) { } }
        string policy = Path.Combine(queueFolder,"policy-id.txt"); if(File.Exists(policy)) {try{File.Delete(policy);}catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }}
    }
    public void Dispose() => cancellation.Cancel();
}
