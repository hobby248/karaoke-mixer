using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace KaraokeMixer.App;

public sealed record PackageFile(string Path, string Sha256);
public sealed record PackageManifest(int Format, string Version, List<PackageFile> Files);

public static class UpdatePackage
{
    public const string ManifestName = "update-manifest.json";
    public const string Executable = "KaraokeMixer.App.exe";
    public static string Resolve(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || relative.Contains('\\') || relative.StartsWith('/') || relative.Split('/').Any(x => x is "" or "." or "..")) throw new InvalidDataException("不安全的更新路徑。");
        foreach (string part in relative.Split('/'))
        {
            string stem = part.Split('.')[0];
            if (part.TrimEnd(' ', '.') != part || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("不安全的 Windows 檔名。");
        }
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新路徑超出程式目錄。");
        for (string? part = full; part != null && part.Length >= fullRoot.TrimEnd(Path.DirectorySeparatorChar).Length; part = Path.GetDirectoryName(part))
            if ((File.Exists(part) || Directory.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("更新目錄不可包含連結或接合點。");
        return full;
    }
    public static PackageManifest Validate(string folder, string? version = null, bool strict = true)
    {
        string manifestPath = Path.Combine(folder, ManifestName);
        if (new FileInfo(manifestPath).Length > 2_000_000) throw new InvalidDataException("更新清單過大。");
        var manifest = JsonSerializer.Deserialize<PackageManifest>(File.ReadAllText(manifestPath)) ?? throw new InvalidDataException("缺少更新清單。");
        if (manifest.Format != 1 || !System.Version.TryParse(manifest.Version, out _) || (version != null && manifest.Version != version) || manifest.Files.Count is < 1 or > 5000) throw new InvalidDataException("更新版本或清單無效。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (!seen.Add(file.Path) || file.Path.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新清單重複。");
            string path = Resolve(folder, file.Path);
            if (!File.Exists(path) || !Digest(path).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新檔案驗證失敗：" + file.Path);
        }
        if (!seen.Contains(Executable)) throw new InvalidDataException("缺少主程式。");
        foreach (string path in strict ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories) : [])
        {
            string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (relative != ManifestName && !seen.Contains(relative)) throw new InvalidDataException("更新包含未列出的檔案。");
        }
        return manifest;
    }
    public static string Digest(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
    public static void Extract(string zipPath, string destination)
    {
        Directory.CreateDirectory(destination);
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > 5000 || zip.Entries.Sum(x => x.Length) > 1_000_000_000) throw new InvalidDataException("更新壓縮包過大。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            if (!seen.Add(entry.FullName)) throw new InvalidDataException("壓縮包包含重複路徑。");
            string path = Resolve(destination, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, false);
        }
    }
}
