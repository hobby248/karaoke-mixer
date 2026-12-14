using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace KaraokeMixer.App;

public static class VbCablePackage
{
    public const string ArchiveName = "VBCABLE_Driver_Pack45.zip";
    public const string ArchiveSha256 = "B950E39F01AF1D04EA623C8F6D8EB9B6EA5C477C637295FABF20631C85116BFB";
    public const string SetupSha256 = "734C35DFA6D98F48782A451633CEB471166EC70D60482FD89A1123D0EE3C4F41";

    /// <summary>Validate the original archive, then extract all original files into a fresh directory.</summary>
    public static string Prepare(string applicationFolder, string workingFolder)
    {
        string archivePath = Path.Combine(applicationFolder, "prerequisites", ArchiveName);
        if (!File.Exists(archivePath)) throw new FileNotFoundException("找不到隨附的 VB-CABLE 安裝包。請完整解壓縮 K 歌混音台。", archivePath);
        using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(ArchiveSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("VB-CABLE 安裝包校驗失敗，已停止啟動安裝。請重新取得完整軟體包。");
        stream.Position = 0;
        string destination = Path.Combine(workingFolder, "VB-CABLE-" + Guid.NewGuid().ToString("N"));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        archive.ExtractToDirectory(destination);
        string setup = Path.Combine(destination, "VBCABLE_Setup_x64.exe");
        using var executable = File.OpenRead(setup);
        if (!Convert.ToHexString(SHA256.HashData(executable)).Equals(SetupSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("VB-CABLE 安裝程式校驗失敗。");
        return setup;
    }
}
