using KaraokeMixer.Audio;
using NAudio.Wave;

public static class NoiseGateChecks
{
    private const int Rate = 48000;

    public static void Run(Action<string, Action> test)
    {
        test("Disabled microphone gate preserves exact mix, monitor and dry samples", () =>
        {
            float[] input = [0.015f, -0.2f, 0.4f, -0.005f];
            var controls = new MixControls { MicGain = .5f, MusicGain = .25f, MusicMonitorGain = .125f, MasterGain = .5f, MonitorMic = true, MicGateThresholdDb = -10 };
            var mix = new MixProvider(new Pattern(input), new Constant(.125f), controls, true);
            float[]? monitor = null, dry = null;
            mix.MonitorSink = (data, count) => monitor = data.Take(count).ToArray();
            mix.RecordingSink = (_, _, data, count) => dry = data.Take(count).ToArray();
            float[] output = Enumerable.Repeat(9f, 1028).ToArray();
            mix.Read(output, 2, 1024);
            Require(mix.MicGateOpen && output[0] == 9 && output[^1] == 9, "Bypass state or sample offset changed");
            for (int i = 0; i < 1024; i++)
            {
                float voice = input[i % input.Length] * .5f;
                Exact(output[i + 2], (voice + .125f * .25f) * .5f);
                Exact(monitor![i], voice * .5f + .125f * .125f);
                Exact(dry![i], voice);
            }
        });

        test("Closed gate removes microphone before gain and boost without changing backing", () =>
        {
            foreach (bool localMusic in new[] { false, true })
            {
                var controls = new MixControls { MicGateEnabled = true, MicGateThresholdDb = -20, MicGain = 8, MicBoostDb = 20, MusicGain = .5f, MusicMonitorGain = .2f, MasterGain = .8f, MonitorMic = true };
                var mix = new MixProvider(new Constant(.001f), new Constant(.15f), controls, localMusic);
                float[]? monitor = null, dry = null;
                mix.MonitorSink = (data, count) => monitor = data.Take(count).ToArray();
                mix.RecordingSink = (_, _, data, count) => dry = data.Take(count).ToArray();
                float[] output = new float[2048]; mix.Read(output, 0, output.Length);
                Require(!mix.MicGateOpen && !mix.MicBoostLimited, "Boost incorrectly opened gate or activated limiter");
                Require(output.All(x => Math.Abs(x - .06f) < 1e-6f), "Backing mix changed");
                Require(monitor!.All(x => Math.Abs(x - (localMusic ? .03f : 0)) < 1e-6f), "Backing monitor changed");
                Require(dry!.All(x => x == 0), "Closed gate leaked into dry recording");
                Near(mix.MicInputPeak, .001f);
            }
        });

        test("Input peak reports finite raw microphone level before gain, gate, boost and mute", () =>
        {
            var controls = new MixControls { MicGateEnabled = true, MicGateThresholdDb = -20, MicGain = 4, MicBoostDb = 20, MusicGain = 0, MasterGain = 1 };
            var mix = new MixProvider(new Pattern([float.NaN, float.PositiveInfinity, float.NegativeInfinity, -.05f, .001f, 0]), new Constant(0), controls, false);
            float[] output = new float[600]; mix.Read(output, 0, output.Length);
            Near(mix.MicInputPeak, .05f);
            Require(output.All(x => x == 0) && !mix.MicGateOpen, "Pre-gate gain contaminated detector");
            controls.MicGateThresholdDb = -45;
            mix.Read(output, 0, output.Length);
            Near(mix.MicInputPeak, .05f);
            Require(mix.MicGateOpen && output.All(float.IsFinite), "Valid raw signal did not open gate safely");
            controls.MicMuted = true;
            mix.Read(output, 0, output.Length);
            Near(mix.MicInputPeak, .05f);
            Require(!mix.MicGateOpen && output.All(x => x == 0), "Mute did not close audible path");
        });

        test("Gate attack is smooth and reaches full level within a few milliseconds", () =>
        {
            var gate = new NoiseGate();
            float[] samples = Signal(.5f, .01); gate.Process(samples, 0, samples.Length, -40);
            Require(gate.IsOpen && samples[0] > 0 && samples[0] < .01f, "Attack jumped or delayed first sample");
            for (int i = 2; i < samples.Length; i += 2)
            {
                Require(samples[i] >= samples[i - 2] && samples[i] - samples[i - 2] < .003f, "Attack contains a discontinuity");
                Exact(samples[i], samples[i + 1]);
            }
            Require(samples[240] > .20f && samples[240] < .30f, "Attack duration outside intended range");
            Exact(samples[^1], .5f);
        });

        test("Short pauses stay open and eventual closure releases smoothly to zero", () =>
        {
            var gate = new NoiseGate(); Apply(gate, .25f, .02, -40);
            float[] pause = Signal(.0001f, .1); gate.Process(pause, 0, pause.Length, -40);
            Require(gate.IsOpen && pause.All(x => x == .0001f), "Hold cut a short vocal pause");
            bool sawRelease = false, sawClosed = false;
            float previous = .0001f;
            for (int block = 0; block < 60; block++)
            {
                float[] tail = Signal(.0001f, .01); gate.Process(tail, 0, tail.Length, -40);
                foreach (float value in tail)
                {
                    Require(value <= previous + 1e-10f, "Release gain increased without a new voice");
                    sawRelease |= value > 0 && value < .00009f;
                    previous = value;
                }
                sawClosed |= !gate.IsOpen;
            }
            Require(sawRelease && sawClosed && previous == 0, "Release skipped fade or never closed");
        });

        test("Gate hysteresis holds an open voice below opening threshold", () =>
        {
            var gate = new NoiseGate(); Apply(gate, .02f, .02, -40);
            float[] between = Signal(.0085f, .5); gate.Process(between, 0, between.Length, -40);
            Require(gate.IsOpen && between.All(x => x == .0085f), "Hysteresis did not retain existing voice");
            var initiallyClosed = new NoiseGate();
            float[] quiet = Signal(.0085f, .5); initiallyClosed.Process(quiet, 0, quiet.Length, -40);
            Require(!initiallyClosed.IsOpen && quiet.All(x => x == 0), "Below-opening voice opened a closed gate");
            Apply(gate, .004f, .6, -40);
            Require(!gate.IsOpen, "Below-closing voice kept gate open indefinitely");
        });

        test("Low frequency voice crosses zero without gate chatter or repeated attacks", () =>
        {
            var gate = new NoiseGate();
            float[] raw = new float[Rate * 2 * 2];
            for (int frame = 0; frame < raw.Length / 2; frame++)
                raw[frame * 2] = raw[frame * 2 + 1] = .02f * MathF.Sin(2 * MathF.PI * 35 * frame / Rate);
            float[] actual = (float[])raw.Clone();
            for (int offset = 0; offset < actual.Length; offset += 96)
            {
                gate.Process(actual, offset, Math.Min(96, actual.Length - offset), -40);
                if (offset < Rate / 5) continue;
                Require(gate.IsOpen, "Low note closed the gate at a zero crossing");
                for (int i = offset; i < Math.Min(offset + 96, actual.Length); i++) Exact(actual[i], raw[i]);
            }
        });

        test("Stereo channels share gain and invalid samples or threshold values remain safe", () =>
        {
            var gate = new NoiseGate();
            float[] stereo = new float[960];
            for (int i = 0; i < stereo.Length; i += 2) { stereo[i] = .002f; stereo[i + 1] = -.02f; }
            gate.Process(stereo, 0, stereo.Length, -40);
            for (int i = 0; i < stereo.Length; i += 2) Near(stereo[i] / .002f, stereo[i + 1] / -.02f, 1e-5f);
            Require(gate.IsOpen && stereo[0] > 0, "Loud right channel failed to open linked gate");
            foreach (float threshold in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                gate.Reset(); Apply(gate, .01f, .02, threshold); Require(gate.IsOpen, "Nonfinite threshold failed safe default");
            }
            gate.Reset(); Apply(gate, .0002f, .02, -1000); Require(gate.IsOpen, "Low threshold not clamped");
            gate.Reset(); Apply(gate, .1f, .02, 1000); Require(!gate.IsOpen, "High threshold not clamped");
            float[] invalid = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, .5f];
            gate.Process(invalid, 0, invalid.Length, -40);
            Require(invalid.All(float.IsFinite), "Nonfinite input reached output");
        });

        test("Gate output is identical across arbitrary complete-frame read boundaries", () =>
        {
            float[] raw = new float[Rate * 2];
            for (int frame = 0; frame < raw.Length / 2; frame++)
            {
                float amplitude = frame < 6000 || frame is >= 18000 and < 25000 ? .04f : .0002f;
                raw[frame * 2] = amplitude * MathF.Sin(frame * .03f);
                raw[frame * 2 + 1] = amplitude * MathF.Cos(frame * .027f);
            }
            float[] whole = (float[])raw.Clone(), chunks = (float[])raw.Clone();
            new NoiseGate().Process(whole, 0, whole.Length, -38);
            var splitGate = new NoiseGate(); int[] sizes = [2, 194, 960, 14, 2048, 480]; int offset = 0, part = 0;
            while (offset < chunks.Length)
            {
                int count = Math.Min(sizes[part++ % sizes.Length], chunks.Length - offset);
                splitGate.Process(chunks, offset, count, -38); offset += count;
            }
            for (int i = 0; i < whole.Length; i++) Exact(chunks[i], whole[i]);
        });

        test("Mute and disable discard gate history before later re-enabling", () =>
        {
            var mic = new Constant(.05f);
            var controls = new MixControls { MicGateEnabled = true, MicGateThresholdDb = -40, MicGain = 1, MasterGain = 1, MusicGain = 0 };
            var mix = new MixProvider(mic, new Constant(0), controls, false); float[] output = new float[960];
            mix.Read(output, 0, output.Length); Require(mix.MicGateOpen, "Warm signal did not open gate");
            controls.MicMuted = true; mix.Read(output, 0, output.Length);
            Require(!mix.MicGateOpen && output.All(x => x == 0), "Muted open gate leaked");
            mic.Value = .001f; controls.MicMuted = false; mix.Read(output, 0, output.Length);
            Require(!mix.MicGateOpen && output.All(x => x == 0), "Unmute reused old open gate");
            mic.Value = .05f; mix.Read(output, 0, output.Length);
            controls.MicGateEnabled = false; mic.Value = .001f; mix.Read(output, 0, output.Length);
            Require(mix.MicGateOpen && output.All(x => x == .001f), "Disable did not immediately bypass");
            controls.MicGateEnabled = true; mix.Read(output, 0, output.Length);
            Require(!mix.MicGateOpen && output.All(x => x == 0), "Re-enable retained old envelope or hold");
            Near(mix.MicInputPeak, .001f);
        });
    }

    private static void Apply(NoiseGate gate, float level, double seconds, float threshold)
    {
        float[] samples = Signal(level, seconds); gate.Process(samples, 0, samples.Length, threshold);
    }
    private static float[] Signal(float value, double seconds) => Enumerable.Repeat(value, (int)Math.Round(Rate * seconds) * 2).ToArray();
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Exact(float actual, float expected) => Require(BitConverter.SingleToInt32Bits(actual) == BitConverter.SingleToInt32Bits(expected), $"Expected exact {expected}, got {actual}");
    private static void Near(float actual, float expected, float tolerance = 1e-6f) => Require(Math.Abs(actual - expected) < tolerance, $"Expected {expected}, got {actual}");

    private sealed class Constant(float value) : ISampleProvider
    {
        public float Value = value;
        public WaveFormat WaveFormat => WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
        public int Read(float[] buffer, int offset, int count) { Array.Fill(buffer, Value, offset, count); return count; }
    }
    private sealed class Pattern(float[] values) : ISampleProvider
    {
        private int position;
        public WaveFormat WaveFormat => WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            for (int i = 0; i < count; i++) buffer[offset + i] = values[position++ % values.Length];
            return count;
        }
    }
}
