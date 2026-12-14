using System.Runtime.InteropServices;

namespace KaraokeMixer.Audio;

// The library stays loaded while delegates are reachable. Only load the packaged path.
internal sealed class RustPitch
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint Size();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Run(ref long state, nuint bytes, ref float samples, nuint count, int key);
    private sealed record Api(Run Process, int Words);
    private static readonly Lazy<Api?> Library = new(Load);
    private static Api? Load()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        var path = Path.Combine(AppContext.BaseDirectory, "karaoke_pitch.dll");
        if (!NativeLibrary.TryLoad(path, out var module)) return null;
        if (NativeLibrary.TryGetExport(module, "km_pitch_v1_size", out var size) &&
            NativeLibrary.TryGetExport(module, "km_pitch_v1_run", out var run))
        {
            nuint bytes = Marshal.GetDelegateForFunctionPointer<Size>(size)();
            if (bytes is > 0 and <= 1048576 && bytes % 8 == 0)
                return new(Marshal.GetDelegateForFunctionPointer<Run>(run), (int)bytes / 8);
        }
        NativeLibrary.Free(module);
        return null;
    }
    public static bool Available => Library.Value != null;
    private readonly Api api = Library.Value!;
    private readonly long[] state;
    public RustPitch() => state = new long[api.Words];
    public void Reset() => Array.Clear(state);
    public bool Process(float[] samples, int offset, int count, int key)
    {
        if (count == 0) return true;
        if ((uint)offset > samples.Length || (uint)count > samples.Length - offset || (count & 1) != 0) return false;
        return api.Process(ref state[0], (nuint)state.Length * 8, ref samples[offset], (nuint)count, key) == 1;
    }
}
