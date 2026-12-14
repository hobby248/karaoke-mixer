using System.IO;
using System.Text.Json;
using System.Windows;
using KaraokeMixer.Audio;
using Microsoft.Web.WebView2.Core;
using NAudio.Wave;

namespace KaraokeMixer.App;

public partial class AccompanimentWindow
{
    internal async Task RunSmokeAsync(string directory, bool online)
    {
        Directory.CreateDirectory(directory);
        await EnsureReadyAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var checks = new List<string>();
        void Assert(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("Browser smoke failed: " + name);
            checks.Add("PASS " + name);
        }
        Assert(AudioProcessId > 0 && AudioProcessId != Environment.ProcessId, "dedicated browser process is the audio target");
        var core = Browser.CoreWebView2;
        string eventLog = Path.Combine(directory, "browser-events.txt");
        core.NavigationStarting += (_, e) => File.AppendAllText(eventLog, $"START {e.NavigationId} {e.Uri} canceled={e.Cancel}\n");
        core.NavigationCompleted += (_, e) => File.AppendAllText(eventLog, $"COMPLETE {e.NavigationId} success={e.IsSuccess} error={e.WebErrorStatus} source={core.Source} status={BrowserStatus.Text}\n");
        core.ProcessFailed += (_, e) => File.AppendAllText(eventLog, $"PROCESS FAILED {e.ProcessFailedKind} {e.Reason} exit={e.ExitCode}\n");
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Finished(object? sender, CoreWebView2NavigationCompletedEventArgs args) { if (args.IsSuccess) loaded.TrySetResult(true); }
        core.NavigationCompleted += Finished;
        string testPage = """
            <!doctype html><meta charset="utf-8"><title>伴奏畫面與歌詞 — 本機驗證</title>
            <style>body{margin:0;background:#10151f;color:#f3f5fa;font:24px 'Microsoft JhengHei UI',sans-serif;text-align:center}header{padding:24px;color:#8ce6c4}main{margin:24px;background:#1b2433;border-radius:18px;padding:28px}canvas{width:75%;height:190px;background:#223950;border-radius:12px}#lyrics{font-size:40px;margin:36px 0}small{color:#b4c8df}</style>
            <header>伴奏視窗 · 本機驗證</header><main><canvas id="picture" width="800" height="190"></canvas><div id="lyrics">歌詞顯示驗證文字</div><small>此畫面為自製測試資料，並非歌曲或 YouTube 畫面。</small></main>
            <script>let c=picture.getContext('2d');c.fillStyle='#8ce6c4';c.font='40px sans-serif';c.fillText('伴奏畫面',290,110);setTimeout(()=>lyrics.textContent='下一行歌詞顯示驗證',450);</script>
            """;
        bool strictCsp = Environment.GetEnvironmentVariable("KARAOKE_SMOKE_CSP") == "1";
        if (strictCsp) testPage = testPage.Replace("<meta charset=\"utf-8\">", "<meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'self' 'unsafe-inline'; worker-src 'self'\">");
        string pages = Path.Combine(directory, "pages");
        Directory.CreateDirectory(pages);
        File.WriteAllText(Path.Combine(pages, "accompaniment.html"), testPage);
        core.AddWebResourceRequestedFilter("https://karaoke-test.local/*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (e.Response != null || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Host != "karaoke-test.local") return;
            string name = uri.AbsolutePath.TrimStart('/');
            bool allowed = name is "accompaniment.html" or "next.html" or "tone.wav";
            string file = Path.Combine(pages, allowed ? name : "missing");
            byte[] bytes = allowed && File.Exists(file) ? File.ReadAllBytes(file) : [];
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(bytes), bytes.Length > 0 ? 200 : 404,
                bytes.Length > 0 ? "OK" : "Not Found", "Content-Type: " + (name.EndsWith(".wav") ? "audio/wav" : "text/html; charset=utf-8") + "\r\nCache-Control: no-store");
        };
        core.Navigate("https://karaoke-test.local/accompaniment.html");
        Assert(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10)), "local accompaniment page renders");
        core.NavigationCompleted -= Finished;
        await Task.Delay(650);
        string text = await core.ExecuteScriptAsync("document.getElementById('lyrics').textContent");
        Assert(JsonSerializer.Deserialize<string>(text) == "下一行歌詞顯示驗證", "page can update visible lyric text");
        await using (var stream = File.Create(Path.Combine(directory, "accompaniment-page.png")))
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        SetFullscreen(true);
        Assert(Toolbar.Visibility == Visibility.Collapsed && WindowStyle == WindowStyle.None, "full-screen hides window controls");
        SetFullscreen(false);
        Assert(Toolbar.Visibility == Visibility.Visible && WindowStyle != WindowStyle.None, "full-screen restores controls");
        // A silent Web Audio stream exercises actual browser-child capture without playing a tone.
        using (var capture = new ProcessLoopbackCapture(AudioProcessId))
        {
            int bytes = 0;
            Exception? failure = null;
            capture.DataAvailable += (_, count) => Interlocked.Add(ref bytes, count);
            capture.Failed += error => failure = error;
            await capture.StartAsync();
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "window.testAudio=new AudioContext();window.testOsc=testAudio.createOscillator();window.testGain=testAudio.createGain();testGain.gain.value=0;testOsc.connect(testGain).connect(testAudio.destination);testOsc.start();testAudio.resume()",
                userGesture = true, awaitPromise = true
            }));
            await Task.Delay(1000);
            await core.ExecuteScriptAsync("testOsc.stop();testAudio.close();");
            if (failure != null) throw failure;
            Assert(bytes > 0, "captures silent audio packets from the dedicated browser tree");
            checks.Add("INFO browser capture bytes=" + bytes);
        }
        // Capture an owned, same-origin WAV without rendering sound to the desktop.
        int probeSeconds = int.TryParse(Environment.GetEnvironmentVariable("KARAOKE_SMOKE_SECONDS"), out int requestedSeconds)
            ? Math.Clamp(requestedSeconds, 12, 600) : 12;
        string tone = Path.Combine(pages,"tone.wav");
        using (var wave = new NAudio.Wave.WaveFileWriter(tone, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000,2)))
        {
            // Keep the long probe inside one resource; a loop emits seeking/seeked
            // and intentionally resets the capture epoch instead of testing clock stability.
            float[] samples = new float[48000 * Math.Max(30, probeSeconds + 5) * 2];
            for(int i=0;i<samples.Length/2;i++) samples[i*2]=samples[i*2+1]=(float)(.2*Math.Sin(2*Math.PI*440*i/48000));
            wave.WriteSamples(samples,0,samples.Length);
        }
        await core.ExecuteScriptAsync("window.pcmTest=document.createElement('audio');pcmTest.src='tone.wav';pcmTest.loop=true;pcmTest.volume=0;document.body.appendChild(pcmTest);");
        core.WebMessageReceived += (_, e) => {
            string message=e.WebMessageAsJson;
            if (message.Length<1024) File.AppendAllText(Path.Combine(directory,"pcm-messages.txt"),message+"\n");
        };
        var pcm = await StartPcmAsync();
        await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression="pcmTest.play()",userGesture=true,awaitPromise=true }));
        await Task.Delay(500);
        // Consume against the actual WASAPI render clock; only silence reaches the device.
        var probe = new SilentPcmProbe(pcm);
        using (var silentOutput = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 40))
        {
            silentOutput.Init(probe.ToWaveProvider()); silentOutput.Play();
            await Task.Delay(3000);
            System.Threading.Thread.Sleep(120); // Deliberate WPF message delivery stall.
            await Task.Delay((probeSeconds - 3) * 1000);
            silentOutput.Stop();
        }
        File.WriteAllText(Path.Combine(directory,"pcm-stability.json"), JsonSerializer.Serialize(new {
            probe.ReadFrames,probe.Peak,probe.GapRuns,probe.StartupGapRuns,probe.Gaps,pcm.Underruns,pcm.Overruns,pcm.BufferedFrames,
            missingFrames=pcmSession?.MissingFrames, probeSeconds, probe.RmsWindows,
            transport="AudioWorklet / f32le base64",uiStallMs=120
        }, new JsonSerializerOptions { WriteIndented=true }));
        Assert(probe.ReadFrames > 48000 * 10 && probe.Peak > .05f, "real render clock consumes browser PCM for over ten seconds without audible output");
        Assert(probe.GapRuns == 0 && pcm.Underruns == 0 && pcmSession?.MissingFrames == 0,
            "after one-second startup, continuous browser PCM survives a 120ms UI stall without zero padding or missing frames");
        float[] pcmSamples = new float[24000]; pcm.Read(pcmSamples,0,pcmSamples.Length);
        Assert(pcmSamples.Max(Math.Abs) > .05f, "browser PCM bridge captures pre-volume media audio");
        Assert(await core.ExecuteScriptAsync("pcmTest.muted") == "true", "browser PCM suppresses original player audio");
        byte[] copied = new byte[pcmSamples.Length * sizeof(float)]; Buffer.BlockCopy(pcmSamples,0,copied,0,copied.Length);
        var captured = new LiveInput(AudioFormat.Stereo); captured.Add(copied,copied.Length);
        var levels = new MixControls { MicGain=1,MusicGain=.01f,MusicMonitorGain=.2f,MasterGain=.8f };
        var mixer = new MixProvider(new SilenceProvider(AudioFormat.Stereo).ToSampleProvider(),captured,levels,true);
        float monitorPeak=0,recordedPeak=0;float[] mixed=new float[pcmSamples.Length];
        mixer.MonitorSink=(data,count)=>monitorPeak=data.Take(count).Max(Math.Abs);
        mixer.RecordingSink=(data,offset,_,count)=>recordedPeak=data.Skip(offset).Take(count).Max(Math.Abs);
        mixer.Read(mixed,0,mixed.Length);float rawPeak=pcmSamples.Max(Math.Abs);
        Assert(Math.Abs(mixed.Max(Math.Abs)-rawPeak*.008f)<.00001f && Math.Abs(monitorPeak-rawPeak*.2f)<.00001f && Math.Abs(recordedPeak-mixed.Max(Math.Abs))<.00001f,"captured browser audio separates 1% audience output from 20% personal monitor and recording");
        captured.Add(copied,copied.Length);levels.MusicMonitorGain=0;
        mixer.Read(mixed,0,mixed.Length);
        Assert(monitorPeak==0 && Math.Abs(mixed.Max(Math.Abs)-rawPeak*.008f)<.00001f,"zero personal browser monitor leaves audience audio unchanged");
        // Exercise the packaged native module with actual WebView2 samples, including mixed backends.
        foreach (bool rustKey in new[] { false, true })
        foreach (bool rustMix in new[] { false, true })
        {
            var clip = new LiveInput(AudioFormat.Stereo);
            clip.Add(copied, copied.Length);
            var shifted = new PitchSource(clip, () => 5, rustKey);
            var combined = new MixProvider(new SilenceProvider(AudioFormat.Stereo).ToSampleProvider(), shifted,
                new MixControls { MusicGain = .2f, MusicMonitorGain = .4f, MasterGain = 1 }, true, rustMix);
            float[] ears = new float[mixed.Length];
            combined.MonitorSink = (samples, n) => Array.Copy(samples, ears, n);
            combined.Read(mixed, 0, mixed.Length);
            Assert(shifted.UsesRust == (rustKey && PitchSource.RustAvailable)
                && combined.UsesRust == (rustMix && MixProvider.RustAvailable)
                && mixed.All(float.IsFinite) && mixed.Max(Math.Abs) > .001f
                && ears.Zip(mixed).All(pair => Math.Abs(pair.First - 2 * pair.Second) < .00001f),
                $"browser PCM pitch and mixer preserve monitor ratio (Rust pitch={shifted.UsesRust}, mix={combined.UsesRust})");
        }
        await VerifyPcmNavigationAsync(directory, pages, pcm, Assert);
        await core.ExecuteScriptAsync("pcmTest.pause()"); await StopPcmAsync();
        Assert(!core.IsMuted, "stopping PCM restores the browser output mute preference");
        core.IsMuted = true;
        await StartPcmAsync(); await StopPcmAsync();
        Assert(core.IsMuted, "an originally muted browser remains muted after stopping PCM");
        core.IsMuted = false;
        await VerifyPcmModuleAccessAndErrorsAsync(Assert);
        Assert(await core.ExecuteScriptAsync("pcmTest.muted") == "false", "stopping PCM restores original mute preference");
        if (online)
        {
            var onlineLoaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnlineFinished(object? sender, CoreWebView2NavigationCompletedEventArgs args)
            { if (core.Source.Contains("youtube.com")) onlineLoaded.TrySetResult(args.IsSuccess); }
            core.NavigationCompleted += OnlineFinished;
            core.Navigate("https://www.youtube.com/results?search_query=karaoke+lyrics");
            Assert(await onlineLoaded.Task.WaitAsync(TimeSpan.FromSeconds(25)), "YouTube search page loads");
            core.NavigationCompleted -= OnlineFinished;
            await Task.Delay(1500);
            await using var stream = File.Create(Path.Combine(directory, "youtube-page.png"));
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            await StartPcmAsync();
            string moduleUrl = PcmModuleUrl(pcmToken!);
            int served = pcmModuleResponses;
            string result = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = "(async()=>{const c=new AudioContext({sampleRate:48000});try{await c.audioWorklet.addModule(" + JsonSerializer.Serialize(moduleUrl) + ",{credentials:'omit'});const n=new AudioWorkletNode(c,'karaoke-capture-2048',{processorOptions:{stream:'probe',paused:true}});n.disconnect();return {loaded:true,sampleRate:c.sampleRate};}catch(e){return {loaded:false,error:e.name};}finally{await c.close();}})()",
                userGesture=true, awaitPromise=true, returnByValue=true
            })).WaitAsync(TimeSpan.FromSeconds(15));
            File.WriteAllText(Path.Combine(directory,"youtube-module.json"),result);
            using var report = JsonDocument.Parse(result);
            bool loadedModule = report.RootElement.TryGetProperty("result", out var evaluation) && evaluation.TryGetProperty("value",out var value) &&
                value.TryGetProperty("loaded",out var success) && success.GetBoolean();
            Assert(loadedModule && pcmModuleResponses>served, "real YouTube page loads the local packaged AudioWorklet with its site policy unchanged");
            await StopPcmAsync();
        }
        Assert(pcmModuleResponses > 0, "packaged worklet module is served locally for the active origin and generation");
        File.WriteAllLines(Path.Combine(directory, "browser-checks.txt"), checks);
    }
    private async Task VerifyPcmNavigationAsync(string directory, string pages, BrowserPcmBuffer input, Action<bool,string> assert)
    {
        var core = Browser.CoreWebView2;
        void CheckLevels(string transition)
        {
            assert(ReferenceEquals(input, pcmSession?.Input), transition + " retains the running mixer input");
            var controls = new MixControls { MusicGain=0, MusicMonitorGain=.2f, MasterGain=1 };
            var mixer = new MixProvider(new SilenceProvider(AudioFormat.Stereo).ToSampleProvider(),input,controls,true);
            float monitor=0,recorded=0; float[] samples=new float[960];
            mixer.MonitorSink=(data,count)=>monitor=data.Take(count).Max(Math.Abs);
            mixer.RecordingSink=(data,offset,_,count)=>recorded=data.Skip(offset).Take(count).Max(Math.Abs);
            mixer.Read(samples,0,samples.Length);
            assert(samples.All(x=>x==0) && recorded==0 && monitor>.02f,
                transition + " audience mute stays silent while personal monitoring has captured audio");
            controls.MusicGain=.01f; controls.MusicMonitorGain=0;
            mixer.Read(samples,0,samples.Length); float peak=samples.Max(Math.Abs);
            assert(peak>.0005f && peak<.003f && monitor==0 && Math.Abs(peak-recorded)<.000001f,
                transition + " 1% audience level and zero personal monitor remain independent including recording");
            assert(core.IsMuted, transition + " browser direct output remains suppressed");
        }
        assert(core.IsMuted, "browser direct output is suppressed before navigating");
        await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new {
            expression="pcmTest.src='tone.wav?second';pcmTest.load();pcmTest.play()", userGesture=true,awaitPromise=true }));
        await Task.Delay(1500); CheckLevels("same-element song replacement");
        await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new {
            expression="pcmTest.pause();pcmTest.remove();window.pcmTest=document.createElement('audio');pcmTest.src='tone.wav';pcmTest.volume=0;document.body.appendChild(pcmTest);pcmTest.play()", userGesture=true,awaitPromise=true }));
        await Task.Delay(1500); CheckLevels("replacement player element");
        await core.ExecuteScriptAsync("history.pushState({},'', '?song=next')");
        await Task.Delay(600); CheckLevels("same-document route change");
        File.WriteAllText(Path.Combine(pages,"next.html"), """
            <!doctype html><meta charset="utf-8"><title>Navigation PCM test</title>
            <script>window.pcmTest=document.createElement('audio');pcmTest.src='tone.wav';pcmTest.volume=0;document.documentElement.appendChild(pcmTest);</script>
            """);
        async Task Navigate(bool reload)
        {
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Completed(object? sender,CoreWebView2NavigationCompletedEventArgs e) { ready.TrySetResult(e.IsSuccess); }
            core.NavigationCompleted+=Completed;
            try
            {
                if(reload) core.Reload(); else core.Navigate("https://karaoke-test.local/next.html");
                assert(core.IsMuted, "browser direct output stays suppressed during navigation");
                assert(await ready.Task.WaitAsync(TimeSpan.FromSeconds(10)), "test navigation completes");
            }
            finally { core.NavigationCompleted-=Completed; }
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new {
                expression="pcmTest.play()",userGesture=true,awaitPromise=true }));
            await Task.Delay(1500);
        }
        await Navigate(false); CheckLevels("full document navigation");
        await Navigate(true); CheckLevels("page reload");
        File.WriteAllText(Path.Combine(directory,"navigation-checks.txt"),"PASS same-element source, replacement player, SPA route, full navigation, reload, independent gain and browser output suppression");
    }

    private async Task VerifyPcmModuleAccessAndErrorsAsync(Action<bool,string> assert)
    {
        var core = Browser.CoreWebView2;
        await StartPcmAsync();
        string oldToken = pcmToken!, oldUrl = PcmModuleUrl(oldToken);
        await StartDocumentPcmAsync();
        string token = pcmToken!, url = PcmModuleUrl(token);
        async Task<int> Status(string address)
        {
            string json=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new {
                expression="fetch("+JsonSerializer.Serialize(address)+",{credentials:'omit'}).then(r=>r.status)",awaitPromise=true,returnByValue=true }));
            using var result=JsonDocument.Parse(json);
            return result.RootElement.GetProperty("result").GetProperty("value").GetInt32();
        }
        assert(await Status(oldUrl)==403,"expired module generation is rejected locally");
        assert(await Status(url)==200,"active module generation serves the packaged resource");
        var failures=new List<string>();
        void Failed(string message) => failures.Add(message);
        PcmFailed+=Failed;
        try
        {
            async Task Error(string generation)
            {
                await core.ExecuteScriptAsync("window.chrome.webview.postMessage("+JsonSerializer.Serialize(new {
                    karaokePcm=generation,code="module_load",error="untrusted error https://private-test.invalid/raw-value" })+");");
                await Task.Delay(150);
            }
            await Error(oldToken);
            assert(failures.Count==0,"old-document errors cannot stop the current capture");
            await Error(token);
            assert(failures.Count==1 && failures[0].Contains("PCM-MODULE") && !failures[0].Contains("private-test") && !failures[0].Contains("raw-value"),
                "module failure reports a fixed actionable code without exposing untrusted page text");
        }
        finally { PcmFailed-=Failed; await StopPcmAsync(); }
        assert(await Status(url)==403,"stopped capture rejects module requests locally");
    }

    private sealed class SilentPcmProbe(BrowserPcmBuffer source) : NAudio.Wave.ISampleProvider
    {
        public NAudio.Wave.WaveFormat WaveFormat => source.WaveFormat;
        public long ReadFrames;
        public float Peak;
        public int GapRuns, StartupGapRuns;
        public List<string> Gaps = new();
        public List<double> RmsWindows = new();
        private double squareSum;
        private int windowFrames;
        private long gapStart;
        private bool started;
        private int zeroRun;
        public int Read(float[] buffer, int offset, int count)
        {
            source.Read(buffer, offset, count);
            for (int i=offset; i+1<offset+count; i+=2)
            {
                float level=Math.Max(Math.Abs(buffer[i]),Math.Abs(buffer[i+1]));
                Peak=Math.Max(Peak,level);
                squareSum += (double)buffer[i] * buffer[i];
                if (++windowFrames == 4800)
                {
                    RmsWindows.Add(Math.Sqrt(squareSum / windowFrames));
                    squareSum = 0; windowFrames = 0;
                }
                if (level>.01f) started=true;
                if (started)
                {
                    if (level==0)
                    {
                        if (zeroRun++==0) gapStart=ReadFrames+(i-offset)/2;
                        if (zeroRun==16)
                        {
                            if (gapStart >= 48000) GapRuns++;
                            else StartupGapRuns++;
                        }
                    }
                    else { if (zeroRun>=16) Gaps.Add($"{gapStart}: {zeroRun} frames"); zeroRun=0; }
                }
            }
            ReadFrames+=count/2;
            Array.Clear(buffer,offset,count);
            return count;
        }
    }

}
