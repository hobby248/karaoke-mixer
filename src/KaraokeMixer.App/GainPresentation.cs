namespace KaraokeMixer.App;

/// <summary>Presentation only: persisted gains and service commands keep their existing units.</summary>
public static class GainPresentation
{
    public static string PercentLabel(double value) => $"{value:0.####}%";
    public static double ExtraPercent(double decibels) => 100 * (Math.Pow(10, Math.Clamp(decibels, 0, 20) / 20) - 1);
    public static double BoostDb(double extraPercent) => 20 * Math.Log10(1 + Math.Clamp(extraPercent, 0, 900) / 100);
    public static string BoostLabel(double decibels) => $"+{ExtraPercent(decibels):0.##}%";
}
