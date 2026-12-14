using System.Text.Json;

namespace KaraokeMixer.App;

// KM1 fixes the order and units of these ten values. It carries no device or account data.
internal sealed record TuningPreset(double Mic, double BoostDb, bool Gate, double GateDb,
    double Music, double Monitor, double Master, double Echo, int Key, int Offset)
{
    private const string Prefix = "KM1.";
    internal const int MaxCodeLength = 512;
    private static bool InRange(double value, double min, double max) => value >= min && value <= max;
    private bool Valid => InRange(Mic, 0, 150) && InRange(BoostDb, 0, 20) && InRange(GateDb, -80, -10)
        && InRange(Music, 0, 150) && InRange(Monitor, 0, 150) && InRange(Master, 0, 100)
        && InRange(Echo, 0, 40) && Key is >= -12 and <= 12 && Offset is >= 0 and <= 2000;

    internal string Encode()
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes<object[]>([Mic, BoostDb, Gate, GateDb, Music, Monitor, Master, Echo, Key, Offset]);
        return Prefix + Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static TuningPreset? Decode(string text)
    {
        if (text.Length > MaxCodeLength) return null;
        text = text.Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        string payload = text[Prefix.Length..];
        if (payload.Length == 0 || payload.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) return null;
        try
        {
            string base64 = payload.Replace('-', '+').Replace('_', '/');
            using var json = JsonDocument.Parse(Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '=')));
            var a = json.RootElement;
            if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() != 10) return null;
            var preset = new TuningPreset(a[0].GetDouble(), a[1].GetDouble(), a[2].GetBoolean(), a[3].GetDouble(),
                a[4].GetDouble(), a[5].GetDouble(), a[6].GetDouble(), a[7].GetDouble(), a[8].GetInt32(), a[9].GetInt32());
            return preset.Valid ? preset : null;
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
        { return null; }
    }
}
