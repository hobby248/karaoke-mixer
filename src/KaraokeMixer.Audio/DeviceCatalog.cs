using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace KaraokeMixer.Audio;

public sealed record AudioDevice(string Id, string Name)
{
    public override string ToString() => Name;
}
public sealed record BrowserProcess(int Id, string Name)
{
    public override string ToString() => $"{Name}  (PID {Id})";
}

public static class DeviceCatalog
{
    public static IReadOnlyList<AudioDevice> List(DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        var result = new List<AudioDevice>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (device) result.Add(new AudioDevice(device.ID, device.FriendlyName));
        }
        return result;
    }

    public static IReadOnlyList<BrowserProcess> Browsers()
    {
        string[] supported = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi"];
        var result = new List<BrowserProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (supported.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase) && process.MainWindowHandle != IntPtr.Zero)
                        result.Add(new BrowserProcess(process.Id, $"{process.ProcessName} — {process.MainWindowTitle}"));
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return result.OrderBy(p => p.Name).ToArray();
    }
}
