using KaraokeMixer.Audio;
using NAudio.Wave;
using System.Diagnostics;

internal static class PitchChecks
{
    static void Require(bool ok,string message)
    {
        if (!ok) throw new Exception(message);
    }
    private static void CheckStereo(bool bench)
    {
        const int rate = 48000, block = 960;
        float[] music = new float[rate * 6];
        for (int i=0; i<music.Length; i+=2)
        {
            double t=Math.PI*i/rate;
            music[i]=(float)(.1*(Math.Sin(220*t)+Math.Sin(330*t)+Math.Sin(440*t)));
            music[i+1]=(float)(.1*(Math.Sin(523*t)+Math.Sin(659*t)+Math.Sin(784*t)));
        }
        foreach (int key in new[]{-5,5})
        foreach (bool rust in new[]{false,true})
        {
            var source = new PitchSource(new ArraySamples(music,AudioFormat.Stereo),()=>key,rust);
            var output = new float[music.Length];
            var times = new double[music.Length/block];
            for (int b=0;b<times.Length;b++)
            {
                long start=Stopwatch.GetTimestamp();
                source.Read(output,b*block,block);
                times[b]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            }
            Require(output.All(float.IsFinite) && source.UsesRust==rust,"stereo render failure");
            var warm=times[100..].Order().ToArray();
            if(bench) Console.WriteLine(FormattableString.Invariant($"chord,{key},{rust},{warm.Average():F2},{warm[(int)(warm.Length*.99)]:F2}"));
            if(!rust) continue;
            foreach(int frequency in new[]{220,330,440,523,659,784})
            {
                double omega=Math.Tau*frequency*Math.Pow(2,key/12d)/rate;
                double re=0,im=0;
                for(int frame=rate;frame<2*rate;frame++)
                {
                    float x=output[frame*2+(frequency<500?0:1)];
                    re+=x*Math.Cos(omega*frame);
                    im+=x*Math.Sin(omega*frame);
                }
                Require(Math.Sqrt(re*re+im*im)*2/rate>.035,$"lost chord tone {frequency}, key={key}");
            }
        }
    }
    public static void Run(bool bench)
    {
        bool available = PitchSource.RustAvailable;
        Console.WriteLine($"Rust loaded: {available}");
        Require(!bench || available, "Benchmark requires native DLL");
        const int rate = 48000, block = 960;
        int key = 0;
        var input = new float[rate * 4];
        for (int i=0; i<input.Length; i+=2) input[i]=(float)(.2*Math.Sin(Math.PI*440*i/rate));
        var source = new PitchSource(new ArraySamples(input,AudioFormat.Stereo),()=>key,true);
        Require(source.UsesRust == available, "unexpected backend");
        var buf = new float[block+4];
        Array.Fill(buf, -2f);
        source.Read(buf,2,block);
        Require(buf.AsSpan(2,block).SequenceEqual(input.AsSpan(0,block)), "bypass changed samples");
        key = 3;
        for(int i=0;i<12;i++) source.Read(buf,2,block);
        Require(buf[1]==-2 && buf[^2]==-2 && buf.All(float.IsFinite), "offset or finite");
        key=0;
        source.Read(buf,2,block);
        Require(buf.AsSpan(2,block).SequenceEqual(input.AsSpan(13*block,block)), "return to zero");
        if (!available) return;
        CheckStereo(bench);
        key=-4;
        source.Read(buf,2,block);
        Require(buf.AsSpan(2,block).IndexOfAnyExcept(0f)<0, "stale tail");
        foreach(int k in bench ? Enumerable.Range(-12,25) : new[]{-12,-5,3,12})
        {
            foreach(bool rust in new[]{false,true})
            {
                var pitch = new PitchSource(new ArraySamples(input, AudioFormat.Stereo),()=>k,rust);
                var output = new float[input.Length];
                var times = new double[input.Length/block];
                long startBytes = GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<times.Length;i++)
                {
                    long start=Stopwatch.GetTimestamp();
                    int n=pitch.Read(output,i*block,block);
                    times[i]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                    Require(n==block,"duration");
                    if (i==49) startBytes=GC.GetAllocatedBytesForCurrentThread();
                }
                long bytes=GC.GetAllocatedBytesForCurrentThread()-startBytes;
                Require(pitch.UsesRust==rust && output.All(float.IsFinite),"processing error");
                int crossings=0;
                double sum=0;
                for(int i=rate;i<3*rate;i+=2)
                {
                    if(output[i-2]<=0 && output[i]>0) crossings++;
                    sum+=output[i]*output[i];
                    Require(output[i+1]==0,"channel bleed");
                }
                double expected=440*Math.Pow(2,k/12d);
                double rms=Math.Sqrt(sum/rate);
                if(bench)
                {
                    var impulse = new float[block*24]; impulse[8192]=.5f;
                    var pulse = new PitchSource(new ArraySamples(impulse,AudioFormat.Stereo),()=>k,rust);
                    var response = new float[impulse.Length];
                    for(int i=0;i<response.Length;i+=block) pulse.Read(response,i,block);
                    int peak=Array.IndexOf(response.Select(Math.Abs).ToArray(),response.Max(x=>Math.Abs(x)));
                    var warm=times[50..].Order().ToArray();
                    Console.WriteLine(FormattableString.Invariant($"{k},{rust},{expected:F2},{crossings},{rms:F4},{warm.Average():F2},{warm[(int)(warm.Length*.99)]:F2},{bytes},{(peak-8192)/96d:F2}"));
                }
                if(rust) Require(Math.Abs(crossings-expected)<expected*.02 && rms>.04 && rms<.35,$"key {k} measured {crossings} rms {rms}");
            }
        }
    }
}
