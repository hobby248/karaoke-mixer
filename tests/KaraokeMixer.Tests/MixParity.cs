using KaraokeMixer.Audio;
using NAudio.Wave;

internal static class MixParity
{
    private sealed class Track(float[] samples) : ISampleProvider, IAudioTimeline
    {
        private int index;
        public int TimelineVersion {get;set;}
        public bool Jump;
        public WaveFormat WaveFormat => AudioFormat.Stereo;
        public int Read(float[] buffer,int offset,int count)
        {
            if (Jump) TimelineVersion++;
            int n=Math.Min(count,samples.Length-index);
            Array.Copy(samples,index,buffer,offset,n);
            index+=n;
            return n;
        }
    }

    public static void Run()
    {
        var rng=new Random(240);
        var input=Enumerable.Range(0,340000).Select(_=>rng.NextSingle()*1.4f-.7f).ToArray();
        input[13]=float.NaN;
        input[44100]=float.PositiveInfinity;
        var backing=input.Reverse().ToArray();
        Console.WriteLine($"Rust mix loaded: {MixProvider.RustAvailable}");
        foreach(bool monitor in new[]{true,false})
        {
            var settings=new MixControls();
            var a=new Track(backing);
            var b=new Track(backing);
            var reference=new MixProvider(new Track(input),a,settings,monitor);
            var candidate=new MixProvider(new Track(input),b,settings,monitor,true);
            float[] expected=new float[4100], actual=new float[4100];
            float[] ears=new float[4096], dry=new float[4096];
            reference.MonitorSink=(s,n)=>Array.Copy(s,ears,n);
            reference.RecordingSink=(_,_,s,n)=>Array.Copy(s,dry,n);
            int taps=0;
            candidate.MonitorSink=(s,n)=>{Compare(ears,s,n,"monitor");taps++;};
            candidate.RecordingSink=(outBuffer,offset,s,n)=>{
                Compare(dry,s,n,"dry");
                Compare(expected,outBuffer,n+offset,"recording");
                taps++;
            };
            for(int i=0;i<320;i++)
            {
                settings.MicGain=i%8==0?0:1.2f;
                settings.MicBoostDb=i%11<6?17:0;
                settings.MicGateEnabled=i%13<5;
                settings.MusicReverbPreset=(i/51)%4;
                settings.MusicReverbStrength=10+i%91;
                settings.ReverbPreset=(i/40)%4;
                settings.ReverbStrength=30+i%71;
                settings.MicMuted=i%57==52;
                settings.MusicMuted=i%37==24;
                settings.ChoirGuest=i%67==42;
                settings.MonitorMic=i%4!=1;
                settings.Echo=i%9==0?0:.4f;
                settings.MasterGain=i%5==0?1.6f:.6f;
                settings.MusicMonitorGain=.32f;
                settings.MusicOffsetMs=i%60<30?0:40;
                a.Jump=b.Jump=i%71==44;
                if(i%97==2){a.TimelineVersion++; b.TimelineVersion++;}
                int n=new[]{960,1024,480,4096,2,1920,256}[i%7];
                Array.Fill(expected,3f);
                Array.Fill(actual,3f);
                reference.Read(expected,2,n);
                candidate.Read(actual,2,n);
                Compare(expected,actual,actual.Length,"output");
                if(candidate.UsesRust!=MixProvider.RustAvailable || reference.MicPeak!=candidate.MicPeak ||
                    reference.MusicPeak!=candidate.MusicPeak || reference.OutputPeak!=candidate.OutputPeak ||
                    reference.MicGateOpen!=candidate.MicGateOpen || reference.Limited!=candidate.Limited ||
                    reference.MicBoostLimited!=candidate.MicBoostLimited)
                    throw new Exception($"Meter or backend mismatch at {i}");
            }
            if(taps!=640) throw new Exception("Missing taps");
        }
    }

    private static void Compare(float[] a,float[] b,int count,string name)
    {
        for(int i=0;i<count;i++)
            if(!float.IsFinite(b[i]) || a[i]!=b[i])
                throw new Exception($"{name} sample {i}: expected {a[i]}, got {b[i]}");
    }
}
