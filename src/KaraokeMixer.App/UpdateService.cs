using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace KaraokeMixer.App;

public sealed record AvailableUpdate(string Version, Uri Package, Uri Checksum);
public static class UpdateService
{
    public const string Repository = "hobby248/karaoke-mixer";
    public static string CurrentVersion
    {
        get { var version = typeof(UpdateService).Assembly.GetName().Version!; return version.ToString(version.Revision > 0 ? 4 : 3); }
    }
    private static HttpClient Client()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KaraokeMixer/" + CurrentVersion); return client;
    }
    private static bool Trusted(Uri uri) => uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.IsDefaultPort &&
        (uri.Host == "github.com" || uri.Host == "api.github.com" || uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");
    private static async Task<HttpResponseMessage> Get(HttpClient client, Uri uri, CancellationToken token)
    {
        for (int i = 0; i < 5; i++)
        {
            if (!Trusted(uri)) throw new InvalidDataException("更新下載位址不受信任。");
            var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            { uri = location.IsAbsoluteUri ? location : new Uri(uri, location); response.Dispose(); continue; }
            try { response.EnsureSuccessStatusCode(); return response; }
            catch { response.Dispose(); throw; }
        }
        throw new HttpRequestException("更新下載重新導向過多。");
    }
    public static Task<AvailableUpdate?> CheckAsync(CancellationToken token) => CheckAsync("stable", token);
    public static async Task<AvailableUpdate?> CheckAsync(string channel, CancellationToken token)
    {
        using var client = Client();
        return await CheckAsync(channel, Version.Parse(CurrentVersion), client, token);
    }
    // The HTTP fixture overload shares production parsing and never downloads an installer.
    internal static async Task<AvailableUpdate?> CheckAsync(string channel, Version currentVersion, HttpClient client, CancellationToken token)
    {
        bool preview = channel == "preview";
        JsonElement? selected = null; Version? highest = null; bool selectedPrerelease = true;
        void Consider(JsonElement release)
        {
            if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                !release.TryGetProperty("prerelease", out var pre) || pre.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                (!preview && pre.GetBoolean()) || !release.TryGetProperty("tag_name", out var tagValue) || tagValue.ValueKind != JsonValueKind.String ||
                !NumericTag(tagValue.GetString(), out _, out var version) || version <= currentVersion) return;
            if (highest == null || version > highest || version == highest && selectedPrerelease && !pre.GetBoolean())
            { highest = version; selectedPrerelease = pre.GetBoolean(); selected = release.Clone(); }
        }
        for (int page = 1; page <= 10; page++)
        {
            var endpoint = new Uri($"https://api.github.com/repos/{Repository}/releases" + (preview ? $"?per_page=100&page={page}" : "/latest"));
            HttpResponseMessage response;
            try { response = await Get(client, endpoint, token); }
            catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
            using (response)
            using (var document = JsonDocument.Parse(await ReadBoundedAsync(response.Content, 2_000_000, token), new JsonDocumentOptions { MaxDepth = 32 }))
            {
                if (!preview) { Consider(document.RootElement); break; }
                if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > 100) throw new InvalidDataException("更新版本清單無效。");
                foreach (var release in document.RootElement.EnumerateArray()) Consider(release);
                if (document.RootElement.GetArrayLength() < 100) break;
                if (page == 10) throw new InvalidDataException("更新版本清單過多，請稍後重試。");
            }
        }
        return selected is { } root ? ReadAssets(root) : null;
    }
    private static bool NumericTag(string? tag, out string version, out Version parsed)
    {
        version = tag?.StartsWith('v') == true ? tag[1..] : tag ?? "";
        parsed = new Version(0, 0);
        return version.Length > 0 && version.All(character => char.IsAsciiDigit(character) || character == '.') && Version.TryParse(version, out parsed!);
    }
    private static AvailableUpdate ReadAssets(JsonElement root)
    {
        string tag = root.GetProperty("tag_name").GetString()!;
        if (!NumericTag(tag, out string version, out _)) throw new InvalidDataException("更新版本無效。");
        string name = $"KaraokeMixer-Windows-x64-v{version}.zip";
        Uri? package = null, checksum = null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) throw new InvalidDataException("新版本缺少完整套件或 SHA-256。");
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("name", out var nameValue) || nameValue.ValueKind != JsonValueKind.String) continue;
            string? assetName = nameValue.GetString();
            if (assetName != name && assetName != name + ".sha256") continue;
            if (!asset.TryGetProperty("browser_download_url", out var url) || url.ValueKind != JsonValueKind.String ||
                !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) || !Trusted(uri) || uri.Host != "github.com" || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.AbsolutePath != $"/{Repository}/releases/download/{tag}/{assetName}") throw new InvalidDataException("版本下載位址不符。");
            if (assetName == name && package != null || assetName == name + ".sha256" && checksum != null) throw new InvalidDataException("更新套件清單重複。");
            if (assetName == name) package = uri; else checksum = uri;
        }
        return package != null && checksum != null ? new(version, package, checksum) : throw new InvalidDataException("新版本缺少完整套件或 SHA-256。");
    }
    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int limit, CancellationToken token)
    {
        if (content.Headers.ContentLength > limit) throw new InvalidDataException("更新回應過大。");
        await using var input = await content.ReadAsStreamAsync(token); using var output = new MemoryStream();
        byte[] buffer = new byte[8192]; int read;
        while ((read = await input.ReadAsync(buffer, token)) != 0)
        { if (output.Length + read > limit) throw new InvalidDataException("更新回應過大。"); await output.WriteAsync(buffer.AsMemory(0, read), token); }
        return output.ToArray();
    }
    public static async Task<string> DownloadAsync(AvailableUpdate update, CancellationToken token)
    {
        string root = Path.Combine(SettingsStore.Folder, "Updates", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        using var client = Client();
        using var checksum = await Get(client, update.Checksum, token);
        string[] hashParts = System.Text.Encoding.UTF8.GetString(await ReadBoundedAsync(checksum.Content, 1024, token)).Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (hashParts.Length is < 1 or > 2 || hashParts[0].Length != 64 || !hashParts[0].All(Uri.IsHexDigit) ||
            hashParts.Length == 2 && hashParts[1].TrimStart('*') != Path.GetFileName(update.Package.AbsolutePath)) throw new InvalidDataException("SHA-256 格式錯誤。");
        string hash = hashParts[0];
        string zip = Path.Combine(root, "package.zip");
        using (var response = await Get(client, update.Package, token))
        {
            if (response.Content.Headers.ContentLength > 400_000_000) throw new InvalidDataException("套件過大。");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using var output = new FileStream(zip, FileMode.CreateNew);
            byte[] buffer = new byte[65536]; long total = 0; int read;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            { total += read; if (total > 400_000_000) throw new InvalidDataException("套件過大。"); await output.WriteAsync(buffer.AsMemory(0, read), token); }
        }
        if (!UpdatePackage.Digest(zip).Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("下載套件 SHA-256 不符，未執行更新。");
        string stage = Path.Combine(root, "stage");
        await Task.Run(() => { UpdatePackage.Extract(zip, stage); UpdatePackage.Validate(stage, update.Version); }, token);
        return stage;
    }
    public static void Launch(string stage)
    {
        string install = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var current = UpdatePackage.Validate(install, strict: false);
        string helper = Path.Combine(Path.GetDirectoryName(stage)!, "helper"); Directory.CreateDirectory(helper);
        foreach (string relative in current.Files.Select(x => x.Path).Append(UpdatePackage.ManifestName))
        { string destination = UpdatePackage.Resolve(helper, relative); Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(UpdatePackage.Resolve(install, relative), destination, false); }
        var info = new ProcessStartInfo(Path.Combine(helper, UpdatePackage.Executable)) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "--apply-update", stage, install, Environment.ProcessId.ToString() }) info.ArgumentList.Add(arg);
        _ = Process.Start(info) ?? throw new IOException("更新程序無法啟動。");
    }
}
