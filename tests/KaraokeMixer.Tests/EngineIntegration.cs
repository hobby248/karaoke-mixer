using KaraokeMixer.Audio;
using NAudio.Wave;

internal static class EngineIntegration
{
    public static void Run()
    {
        var dir=Directory.CreateTempSubdirectory("karaoke-rc-");
        try
        {
            var file=Path.Combine(dir.FullName,"伴奏.wav");
            const int n=960, blocks=100;
            float[] tone=new float[2*n*blocks];
            for (int i=0;i<tone.Length;i+=2)
            {
                tone[i]=.15f*MathF.Sin(MathF.PI*330*i/AudioFormat.Rate);
                tone[i+1]=.12f*MathF.Sin(MathF.PI*550*i/AudioFormat.Rate);
            }
            using (var writer=new WaveFileWriter(file,AudioFormat.Stereo)) writer.WriteSamples(tone,0,tone.Length);
            byte[]? referenceDry=null;
            foreach(bool pitch in new[]{false,true})
            {
                byte[]? referenceMix=null;
                foreach(bool native in new[]{false,true})
                {
                    var c=new MixControls{MusicOffsetMs=35,MonitorMic=true,MicBoostDb=6,ReverbStrength=65,ReverbPreset=2,MusicReverbPreset=1,MusicReverbStrength=35,Echo=.15f};
                    using var song=new SongSource(file,()=>c.Key,pitch);
                    var mixer=new MixProvider(new Constant(.08f),song,c,true,native);
                    int monitored=0;
                    float[] output=new float[n*blocks+2];
                    mixer.MonitorSink=(s,count)=>{
                        if(!s.AsSpan(0,count).ToArray().All(float.IsFinite)) throw new Exception("Nonfinite monitor");
                        monitored+=count;
                    };
                    string prefix;
                    using(var recorder=new DualTrackRecorder(dir.FullName))
                    {
                        prefix=recorder.Prefix;
                        mixer.RecordingSink=recorder.Enqueue;
                        song.Play();
                        for(int i=0;i<blocks;i++)
                        {
                            if(i==12)c.Key=4;
                            if(i==30)song.Seek(TimeSpan.FromMilliseconds(550));
                            if(i==45)song.Pause();
                            if(i==49)song.Play();
                            if(i==55)c.Key=-3;
                            if(i==70)c.MusicOffsetMs=0;
                            if(i==80)c.Key=0;
                            if(i==90)c.MicMuted=true;
                            if(mixer.Read(output,2+i*n,n)!=n || song.UsesRustPitch!=(pitch&&PitchSource.RustAvailable)
                                || mixer.UsesRust!=(native&&MixProvider.RustAvailable))throw new Exception("Backend or duration mismatch");
                        }
                    }
                    var mix=File.ReadAllBytes(prefix+"-mix.wav");
                    var dry=File.ReadAllBytes(prefix+"-mic.wav");
                    if(monitored!=n*blocks || mix.Length!=44+2*monitored || dry.Length!=mix.Length)
                        throw new Exception("Unaligned WAV or monitor");
                    for(int i=0;i<monitored;i++)
                    {
                        float x=output[2+i];
                        if(!float.IsFinite(x) || BitConverter.ToInt16(mix,44+i*2)!=(short)Math.Round(x*32767))
                            throw new Exception("Recording diverged from audience");
                    }
                    if(referenceDry!=null && !dry.SequenceEqual(referenceDry)) throw new Exception("Dry track changed by DSP selection");
                    if(referenceMix!=null && !mix.SequenceEqual(referenceMix)) throw new Exception("Mixer changed encoded samples");
                    if(dry.AsSpan(44+90*n*2).IndexOfAnyExcept((byte)0)>=0) throw new Exception("Muted mic recorded");
                    referenceDry=dry;
                    referenceMix=mix;
                }
            }
        }
        finally { dir.Delete(true); }
    }
}
