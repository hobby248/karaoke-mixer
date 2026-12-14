using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using KaraokeMixer.Shared;

namespace KaraokeMixer.App;

/// <summary>A bounded, consent-scoped queue. Error messages and stack traces never enter it.</summary>
internal sealed class AutomaticErrors(string folder, string version)
{
    private const int MaxPending = 20;
    private readonly object gate = new();
    private readonly HashSet<string> captured = [];
    private readonly SemaphoreSlim sending = new(1);
    private Guid? captureConsent;
    private CancellationTokenSource? activeUpload;
    private string ConsentPath => Path.Combine(folder, "consent");
    internal static AutomaticErrors? Current { get; private set; }

    internal static void Initialize()
    {
        if (UsageConfiguration.Load() is { } config)
            Current = new(Path.Combine(SettingsStore.Folder, "AutomaticErrors-v1", config.PolicyId), UpdateService.CurrentVersion);
    }

    private Guid? ConsentId()
    {
        try { return Guid.TryParseExact(File.ReadAllText(ConsentPath), "N", out Guid id) && id != Guid.Empty ? id : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal bool Enabled => ConsentId().HasValue;

    internal void SetEnabled(bool enabled)
    {
        lock (gate)
        {
            if (enabled)
            {
                if (Enabled) return;
                Directory.CreateDirectory(folder);
                SaveAtomic(ConsentPath, Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N")), overwrite: true);
                captured.Clear();
            }
            else
            {
                File.Delete(ConsentPath);
                activeUpload?.Cancel();
                captured.Clear();
                foreach (string path in PendingFiles()) DeleteQuietly(path);
            }
        }
    }

    internal void Capture(string code)
    {
        if (!AutomaticErrorReport.KnownCode(code)) return;
        lock (gate)
        {
            try
            {
                if (ConsentId() is not { } consent) return;
                if (captureConsent != consent) { captured.Clear(); captureConsent = consent; }
                string prefix = consent.ToString("N") + "-";
                if (captured.Contains(code) || PendingFiles().Where(p => Path.GetFileName(p).StartsWith(prefix, StringComparison.Ordinal)).Take(MaxPending).Count() >= MaxPending) return;
                var report = new AutomaticErrorReport(Guid.NewGuid(), DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), version, code, true);
                SaveAtomic(Path.Combine(folder, prefix + report.Id.ToString("N") + ".json"), JsonSerializer.SerializeToUtf8Bytes(report));
                captured.Add(code);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Optional capture cannot interrupt the app or crash handling. */ }
        }
    }

    internal async Task FlushAsync(Func<AutomaticErrorReport, CancellationToken, Task<bool>> upload, CancellationToken token)
    {
        if (!sending.Wait(0)) return;
        using var uploadLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            Guid consent;
            lock (gate)
            {
                if (ConsentId() is not { } id) return;
                consent = id;
                activeUpload = uploadLifetime;
            }
            token = uploadLifetime.Token;
            int attempts = 0;
            foreach (string path in PendingFiles())
            {
                if (token.IsCancellationRequested || ConsentId() != consent) return;
                if (!Path.GetFileName(path).StartsWith(consent.ToString("N") + "-", StringComparison.Ordinal)) { DeleteQuietly(path); continue; }
                AutomaticErrorReport? report;
                try
                {
                    using var file = File.OpenRead(path);
                    report = file.Length <= 512 ? JsonSerializer.Deserialize<AutomaticErrorReport>(file) : null;
                }
                catch (JsonException) { report = null; }
                catch (IOException) { continue; }
                if (report == null || !report.IsValid(DateTime.UtcNow, AutomaticErrorReport.MaxPendingDays)) { DeleteQuietly(path); continue; }
                if (ConsentId() != consent || ++attempts > 4 || !await upload(report, token)) return;
                DeleteQuietly(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        finally
        {
            lock (gate) { if (activeUpload == uploadLifetime) activeUpload = null; }
            sending.Release();
        }
    }

    private IEnumerable<string> PendingFiles() => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json") : [];

    private static void SaveAtomic(string path, byte[] content, bool overwrite = false)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { stream.Write(content); stream.Flush(true); }
            File.Move(temp, path, overwrite);
        }
        finally { DeleteQuietly(temp); }
    }

    private static void DeleteQuietly(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
