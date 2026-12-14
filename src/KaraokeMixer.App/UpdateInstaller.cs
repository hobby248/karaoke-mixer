using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace KaraokeMixer.App;

public static class UpdateInstaller
{
    internal static string NormalizeInstall(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static bool SameInstall(string first, string second) =>
        NormalizeInstall(first).Equals(NormalizeInstall(second), StringComparison.OrdinalIgnoreCase);
    public static void Replace(string stage, string install, Action<string>? afterCopy = null)
    {
        install = NormalizeInstall(install);
        var package = UpdatePackage.Validate(stage);
        var owned = UpdatePackage.Validate(install, strict: false).Files.Select(x => x.Path).Append(UpdatePackage.ManifestName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in package.Files)
            if (!owned.Contains(file.Path) && File.Exists(UpdatePackage.Resolve(install, file.Path))) throw new IOException("新套件與個人檔案同名，已取消更新：" + file.Path);
        string backup = Path.Combine(Path.GetDirectoryName(stage)!, "backup"); Directory.CreateDirectory(backup);
        string journal = Path.Combine(Path.GetDirectoryName(stage)!, "transaction.json");
        var paths = package.Files.Select(x => x.Path).Append(UpdatePackage.ManifestName).ToArray();
        var expected = package.Files.ToDictionary(x => x.Path, x => x.Sha256, StringComparer.OrdinalIgnoreCase);
        expected[UpdatePackage.ManifestName] = UpdatePackage.Digest(Path.Combine(stage, UpdatePackage.ManifestName));
        var existing = paths.ToDictionary(x => x, x => File.Exists(UpdatePackage.Resolve(install, x)));
        // Full backup completes before the first installed byte changes.
        foreach (string relative in paths.Where(x => existing[x]))
        { string target = UpdatePackage.Resolve(backup, relative); Directory.CreateDirectory(Path.GetDirectoryName(target)!); CopyDurable(UpdatePackage.Resolve(install, relative), target, false); }
        using (var file = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        { JsonSerializer.Serialize(file, new { Install = install, Existing = existing }); file.Flush(true); }
        try
        {
            foreach (string relative in paths)
            {
                string destination = UpdatePackage.Resolve(install, relative);
                // Identical runtime files can be mapped by Windows; they need no replacement.
                if (File.Exists(destination) && UpdatePackage.Digest(destination).Equals(expected[relative], StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".update-new";
                try { CopyDurable(UpdatePackage.Resolve(stage, relative), temporary, false); File.Move(temporary, destination, true); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                afterCopy?.Invoke(relative);
            }
        }
        catch { Rollback(stage, install); throw; }
    }
    public static void Rollback(string stage, string install)
    {
        string root = Path.GetDirectoryName(stage)!;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "transaction.json")));
        if (!SameInstall(doc.RootElement.GetProperty("Install").GetString()!, install)) throw new InvalidDataException("復原目錄不符。");
        foreach (var property in doc.RootElement.GetProperty("Existing").EnumerateObject())
        {
            string destination = UpdatePackage.Resolve(install, property.Name);
            if (property.Value.GetBoolean())
            {
                string source = UpdatePackage.Resolve(Path.Combine(root, "backup"), property.Name);
                if (!File.Exists(destination) || !UpdatePackage.Digest(destination).Equals(UpdatePackage.Digest(source), StringComparison.OrdinalIgnoreCase))
                {
                    string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".update-restore";
                    try { CopyDurable(source, temporary, false); File.Move(temporary, destination, true); }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
            }
            else if (File.Exists(destination)) File.Delete(destination);
        }
        File.WriteAllText(Path.Combine(root, "rolled-back.txt"), DateTime.UtcNow.ToString("O"));
    }
    private static void CopyDurable(string source, string target, bool overwrite)
    {
        using var input = File.OpenRead(source);
        using var output = new FileStream(target, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output); output.Flush(true);
    }
    public static async Task RunAsync(string stage, string install, int parent, bool relaunch = true)
    {
        // Helper lives outside install, and never kills a running mixer.
        try { using var process = Process.GetProcessById(parent); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(5)); }
        catch (ArgumentException) { }
        string root = Path.GetDirectoryName(stage)!;
        var updateLock = UpdateLease.TryAcquire(install) ?? throw new IOException("另一個混音台或更新程序仍在執行，未修改檔案。");
        try
        {
            Replace(stage, install);
            string expected = UpdatePackage.Validate(stage).Version;
            string ack = Path.Combine(root, "verified.txt");
            if (File.Exists(ack)) File.Delete(ack);
            var info = new ProcessStartInfo(Path.Combine(install, UpdatePackage.Executable)) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("--update-verify"); info.ArgumentList.Add(ack);
            using var check = Process.Start(info) ?? throw new IOException("新版主程式無法啟動。");
            try { await check.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
            catch (TimeoutException) { if (!check.HasExited) check.Kill(); await check.WaitForExitAsync(); throw new IOException("新版驗證逾時，已停止驗證程序。"); }
            if (check.ExitCode != 0 || !File.Exists(ack) || File.ReadAllText(ack) != expected) throw new IOException("新版啟動或版本驗證失敗。");
            File.WriteAllText(Path.Combine(root, "completed.txt"), DateTime.UtcNow.ToString("O"));
        }
        catch { if (File.Exists(Path.Combine(root,"transaction.json")) && !File.Exists(Path.Combine(root,"rolled-back.txt"))) Rollback(stage, install); throw; }
        finally { UpdateLease.Release(updateLock); }
        if(relaunch) Process.Start(new ProcessStartInfo(Path.Combine(install, UpdatePackage.Executable)) { UseShellExecute = true });
    }
    public static string? FindPending(string install)
    {
        string updates = Path.Combine(SettingsStore.Folder, "Updates");
        if (!Directory.Exists(updates)) return null;
        foreach (string root in Directory.EnumerateDirectories(updates))
        {
            if (!File.Exists(Path.Combine(root, "transaction.json")) || File.Exists(Path.Combine(root, "completed.txt")) || File.Exists(Path.Combine(root, "rolled-back.txt"))) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "transaction.json")));
            if (SameInstall(doc.RootElement.GetProperty("Install").GetString()!, install)) return Path.Combine(root,"stage");
        }
        return null;
    }
    public static async Task RecoverAsync(string stage, string install, int parent)
    {
        try { using var process = Process.GetProcessById(parent); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(5)); } catch (ArgumentException) { }
        var lease = UpdateLease.TryAcquire(install) ?? throw new IOException("請先關閉其他混音台。");
        try { Rollback(stage, install); } finally { UpdateLease.Release(lease); }
        Process.Start(new ProcessStartInfo(Path.Combine(install,UpdatePackage.Executable)) { UseShellExecute=true });
    }
}
