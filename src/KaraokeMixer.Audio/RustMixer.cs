using System.Runtime.InteropServices;

namespace KaraokeMixer.Audio;

// The library stays loaded while delegates are reachable. Only load the packaged path.
internal sealed class RustMixer
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint Size();
    [StructLayout(LayoutKind.Sequential)]
    internal struct Parameters
    {
        public float Mic, Backing, Monitor, Master, Echo, Boost, Release, Limiter;
        public int Preset, Strength, Flags;
        public float MicPeak, MusicPeak, OutputPeak;
        public int Limited;
    }
    private static readonly nuint ParameterSize = (nuint)Marshal.SizeOf<Parameters>();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Run(ref long state, nuint bytes, ref Parameters p, nuint parameterSize,
        ref float mic, ref float music, ref float dry, ref float output, nuint count);
    private sealed record Api(Run Process, int Words);
    private static readonly Lazy<Api?> Library = new(Load);
    private static Api? Load()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        var path = Path.Combine(AppContext.BaseDirectory, "karaoke_pitch.dll");
        if (!NativeLibrary.TryLoad(path, out var module)) return null;
        if (NativeLibrary.TryGetExport(module, "km_mix_v1_size", out var size) &&
            NativeLibrary.TryGetExport(module, "km_mix_v1_run", out var run))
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
    public RustMixer() => state = new long[api.Words];
    public bool Process(ref Parameters p, float[] mic, float[] music, float[] dry, float[] output, int offset, int count)
    {
        if (count == 0) return true;
        if ((uint)count > mic.Length || count > music.Length || count > dry.Length ||
            (uint)offset > output.Length || count > output.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        return api.Process(ref state[0], (nuint)state.Length * 8, ref p, ParameterSize,
            ref mic[0], ref music[0], ref dry[0], ref output[offset], (nuint)count) == 1;
    }
}
