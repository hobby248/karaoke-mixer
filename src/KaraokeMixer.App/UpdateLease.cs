using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KaraokeMixer.App;

public static class UpdateLease
{
    public static Mutex? TryAcquire(string install)
    {
        string identity = Path.GetFullPath(install).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        string name = "Local\\KaraokeMixer-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        var mutex = new Mutex(false, name);
        try { if (mutex.WaitOne(0)) return mutex; }
        catch (AbandonedMutexException) { return mutex; }
        mutex.Dispose(); return null;
    }
    public static void Release(Mutex? mutex) { if (mutex == null) return; mutex.ReleaseMutex(); mutex.Dispose(); }
}
