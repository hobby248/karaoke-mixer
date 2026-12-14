using KaraokeMixer.Audio;
using System.Diagnostics;
using NAudio.Wave;

internal static class MixBench
{
    private sealed class Signal(float hz) : ISampleProvider
    {
        private readonly float[] samples = Enumerable.Range(0,960)
            .Select(i => .5f*MathF.Sin(MathF.PI*i*hz/48000)).ToArray();
        public WaveFormat WaveFormat => AudioFormat.Stereo;
        public int Read(float[] b,int offset,int count)
        {
            Array.Copy(samples,0,b,offset,count);
            return count;
        }
    }

    public static void Run(bool includePcm)
    {
        var output=new float[960];
        var mic=new Signal(440);
        var music=new Signal(220);
        var pcm=new byte[3840];
        var dry=new float[960];
        mic.Read(dry,0,960);
        music.Read(output,0,960);
        Console.WriteLine("mode,backend,mean_us,p99_us,allocated_bytes");
        // The separate encoding microbenchmark uses an internal symbol available before obfuscation.
        if (includePcm) Measure("pcm","C#",()=>DualTrackRecorder.Encode(output,0,dry,960,pcm));
        GC.KeepAlive(pcm);
        if (!MixProvider.RustAvailable) throw new Exception("Missing Rust mixer");
        foreach(int mode in new[]{0,1,2})
        foreach(bool rust in new[]{false,true})
        {
            var controls=new MixControls{ReverbPreset=mode==0?0:3,ReverbStrength=60,
                MicBoostDb=mode==2?12:0, Echo=mode==2?.2f:0, MusicOffsetMs=mode==2?150:0,MonitorMic=true};
            var mixer=new MixProvider(mic,music,controls,true,rust);
            Measure(new[]{"basic","reverb","full"}[mode],rust?"Rust":"C#",()=>mixer.Read(output,0,960));
            if (mixer.UsesRust!=rust) throw new Exception("Unexpected fallback");
        }
    }
    private static void Measure(string name,string backend,Action action)
    {
        double[] times=new double[8000];
        for(int i=0;i<3000;i++)action();
        long bytes=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<times.Length;i++){
            long start=Stopwatch.GetTimestamp();
            action();
            times[i]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }
        bytes=GC.GetAllocatedBytesForCurrentThread()-bytes;
        Array.Sort(times);
        Console.WriteLine(FormattableString.Invariant($"{name},{backend},{times.Average():F3},{times[7920]:F3},{bytes}"));
    }
}
