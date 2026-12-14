using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace KaraokeMixer.App;

/// <summary>A local application identity, not a hardware fingerprint.</summary>
public sealed record ClientIdentity(Guid ClientId, string Secret);

public static class ClientIdentityStore
{
    public static ClientIdentity LoadOrCreate(string? folder = null)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder ?? SettingsStore.Folder));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "client-identity.json");
        string lockName = "Local\\KaraokeIdentity-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder.ToUpperInvariant())));
        using var mutex = new Mutex(false, lockName);
        bool acquired;
        try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("無法讀取程式識別資料，請稍後重試。");
        try
        {
            if (File.Exists(path))
            {
                try { return Read(path); }
                catch (Exception error) when (error is JsonException or InvalidDataException)
                {
                    // Never silently create another ID when an established identity is damaged.
                    if (!File.Exists(path + ".bak")) throw new InvalidDataException("程式識別資料損壞，請保留檔案並聯絡作者。", error);
                    var backup = Read(path + ".bak");
                    File.Copy(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
                    Write(path, backup);
                    return backup;
                }
            }
            if (File.Exists(path + ".bak"))
            {
                var backup = Read(path + ".bak"); Write(path, backup); return backup;
            }
            var value = new ClientIdentity(Guid.NewGuid(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            Write(path, value);
            File.Copy(path, path + ".bak");
            return value;
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal static bool Valid(ClientIdentity value) => value.ClientId != Guid.Empty && value.Secret is { Length: 64 } && value.Secret.All(Uri.IsHexDigit);
    private static ClientIdentity Read(string path)
    {
        if (new FileInfo(path).Length > 4096) throw new InvalidDataException("程式識別資料格式錯誤。");
        var value = JsonSerializer.Deserialize<ClientIdentity>(File.ReadAllText(path));
        return value != null && Valid(value) ? value : throw new InvalidDataException("程式識別資料格式錯誤。");
    }
    private static void Write(string path, ClientIdentity value)
    {
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, value); stream.Flush(true); }
            File.Move(pending, path, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}
