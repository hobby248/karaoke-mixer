using System.Diagnostics;

namespace KaraokeMixer.App;

internal sealed class ChoirClock
{
    private readonly Queue<(double Offset, double Rtt)> samples = new();
    internal static double LocalMs => Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency);
    internal bool Ready => samples.Count != 0;
    internal double ServerMs => LocalMs + samples.MinBy(s => s.Rtt).Offset;
    internal void Observe(long serverMs, double sent, double received)
    {
        double rtt = received - sent;
        if (rtt is < 0 or > 1200) return;
        samples.Enqueue((serverMs - (sent + received) / 2, rtt));
        if (samples.Count > 8) samples.Dequeue();
    }
    internal void Clear() => samples.Clear();
}
