namespace KaraokeMixer.App;

/// <summary>Decibel presentation for the existing nonnegative percentage gain contract.</summary>
public static class MusicLevel
{
    public const double MinimumDb = -80;
    public const double MaximumPercent = 150;
    public const double MaximumDb = 3.5218251811136247;

    public static double FromPercent(double percent)
    {
        if (!double.IsFinite(percent) || percent <= 0) return MinimumDb;
        return Math.Clamp(20 * Math.Log10(Math.Min(percent, MaximumPercent) / 100), MinimumDb, MaximumDb);
    }

    public static double ToPercent(double decibels)
    {
        if (!double.IsFinite(decibels) || decibels <= MinimumDb) return 0;
        return Math.Min(MaximumPercent, 100 * Math.Pow(10, Math.Min(decibels, MaximumDb) / 20));
    }

    public static string Label(double decibels) => decibels <= MinimumDb
        ? "靜音"
        : $"{decibels:0.0} dB";
}
