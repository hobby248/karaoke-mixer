using KaraokeMixer.Audio;
using KaraokeMixer.App;
using NAudio.Wave;

internal static class MusicReverbChecks
{
    private sealed class Beat : ISampleProvider, IAudioTimeline
    {
        public int TimelineVersion {get;set;}
        public WaveFormat WaveFormat => AudioFormat.Stereo;
        private bool sent;
        public int Read(float[] data,int offset,int count)
        {
            Array.Clear(data,offset,count);
            if(!sent) {data[offset]=.5f; data[offset+1]=.25f; sent=true;}
            return count;
        }
    }
    private static void Require(bool ok,string name)
    {
        if(!ok) throw new Exception(name);
    }
    public static void Run()
    {
        foreach(bool rust in new[]{true,false})
        foreach(int mode in new[]{0,1,2,3})
        {
            var controls=new MixControls { MicMuted=true, MusicGain=1, MasterGain=1, MusicMonitorGain=1,
                MusicOffsetMs=10, MusicReverbPreset=mode, MusicReverbStrength=100 };
            var beat=new Beat();
            var mixer=new MixProvider(new Constant(.25f),beat,controls,true,rust);
            float[] output=new float[48000], monitor=new float[48000], recording=new float[48000];
            mixer.MonitorSink=(s,n)=>Array.Copy(s,monitor,n);
            mixer.RecordingSink=(s,pos,dry,n)=>{
                Require(dry.AsSpan(0,n).IndexOfAnyExcept(0f)<0,"music reached dry mic");
                Array.Copy(s,pos,recording,0,n);
            };
            mixer.Read(output,0,output.Length);
            Require(output.SequenceEqual(recording),"recording changed");
            Require(monitor[0]==.5f && output[960]==.5f && output.AsSpan(0,960).IndexOfAnyExcept(0f)<0,
                "direct sound or audience offset changed");
            Require(monitor.AsSpan(0,output.Length-960).SequenceEqual(output.AsSpan(960)),"wet offset mismatch");
            Require((monitor.AsSpan(2).IndexOfAnyExcept(0f)>=0)==(mode!=0),"unexpected reverb tail");
            beat.TimelineVersion++;
            mixer.Read(output,0,output.Length);
            Require(output.All(x=>x==0) && monitor.All(x=>x==0),"old tail after seek");

            controls.MicMuted=false;
            controls.MonitorMic=true;
            controls.MusicOffsetMs=0;
            var voice=new MixProvider(new Constant(.25f),new Constant(0),controls,true,rust);
            voice.Read(output,0,output.Length);
            Require(output.All(x=>x==.25f),"music preset affected mic");
            controls.MusicReverbStrength=0;
            var bypass=new MixProvider(new Constant(0),new Beat(),controls,true,rust);
            bypass.Read(output,0,output.Length);
            Require(output.AsSpan(2).IndexOfAnyExcept(0f)<0,"zero strength created tail");
        }
        var folder=Directory.CreateTempSubdirectory("music-reverb-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName,"settings.json"),"{\"ReverbPreset\":3}");
            var settings=SettingsStore.Load(folder.FullName);
            Require(settings.MusicReverbPreset==0 && settings.MusicReverbStrength==20,"legacy defaults");
            settings.MusicReverbPreset=1; settings.MusicReverbStrength=42;
            SettingsStore.Save(settings,folder.FullName);
            var saved=SettingsStore.Load(folder.FullName);
            Require(saved.ReverbPreset==3 && saved.MusicReverbPreset==1 && saved.MusicReverbStrength==42,"settings");
        }
        finally {folder.Delete(true);}
    }
}
