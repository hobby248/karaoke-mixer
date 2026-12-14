using KaraokeMixer.Audio;

internal static class ReverbIsolation
{
    public static void Run()
    {
        var dir=Directory.CreateTempSubdirectory("karaoke-isolation-");
        try
        {
            const int n=960, size=100*n;
            var song=new float[size];
            for(int i=0;i<size/2;i++)
                song[i]=.25f*MathF.Sin(MathF.PI*i*440/48000);
            song[0]=song[1]=.7f;
            var spill=new float[size];
            Array.Copy(song,0,spill,1920,size-1920);
            (float[] output,float[] monitor,byte[] mixed,byte[] dry) Render(bool rust,int preset,bool leak,bool mute)
            {
                var c=new MixControls { ReverbPreset=preset, ReverbStrength=100, MonitorMic=true,
                    MicMuted=mute, MusicOffsetMs=50, MusicMonitorGain=.3f, MusicGain=.8f };
                var mixer=new MixProvider(new ArraySamples(leak?spill:new float[size],AudioFormat.Stereo),
                    new ArraySamples(song,AudioFormat.Stereo),c,true,rust);
                var output=new float[size];
                var monitor=new float[size];
                int pos=0;
                string prefix;
                using(var recorder=new DualTrackRecorder(dir.FullName))
                {
                    prefix=recorder.Prefix;
                    mixer.RecordingSink=recorder.Enqueue;
                    mixer.MonitorSink=(data,count)=>{Array.Copy(data,0,monitor,pos,count);pos+=count;};
                    for(int i=0;i<size;i+=n)mixer.Read(output,i,n);
                }
                if(mixer.UsesRust!=(rust && MixProvider.RustAvailable) || pos!=size || output.Max()<.1f || monitor.Max()<.05f)
                    throw new Exception("Invalid render");
                return (output,monitor,File.ReadAllBytes(prefix+"-mix.wav"),File.ReadAllBytes(prefix+"-mic.wav"));
            }
            foreach(bool rust in new[]{false,true})
            {
                var baseline=Render(rust,0,false,false);
                if(baseline.dry.AsSpan(44).IndexOfAnyExcept((byte)0)>=0)throw new Exception("Backing in dry track");
                foreach(int mode in new[]{1,2,3})
                foreach(bool mutedLeak in new[]{false,true})
                {
                    var test=Render(rust,mode,mutedLeak,mutedLeak);
                    if(!baseline.output.SequenceEqual(test.output) || !baseline.monitor.SequenceEqual(test.monitor)
                        || !baseline.mixed.SequenceEqual(test.mixed) || !baseline.dry.SequenceEqual(test.dry))
                        throw new Exception($"Reverb altered backing rust={rust} mode={mode} mutedLeak={mutedLeak}");
                }
                var leaked=Render(rust,3,true,false);
                var direct=Render(rust,0,true,false);
                if(leaked.mixed.SequenceEqual(direct.mixed) || !leaked.dry.SequenceEqual(direct.dry)
                    || leaked.dry.SequenceEqual(baseline.dry))throw new Exception("Spill positive control failed");
            }
        }
        finally {dir.Delete(true);}
    }
}
