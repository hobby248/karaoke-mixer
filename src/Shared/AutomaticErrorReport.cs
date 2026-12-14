using System.Globalization;

namespace KaraokeMixer.Shared;

public sealed record AutomaticErrorReport(Guid Id, string Day, string Version, string Code, bool Consent)
{
    public const int MaxPendingDays = 7;
    public static bool KnownCode(string? code) => code is "crash" or "audio" or "record" or "media" or "update";
    public static string CountKey(string code) => "automatic_" + code + "_error";
    public static string[] CountKeys => ["automatic_crash_error", "automatic_audio_error", "automatic_record_error", "automatic_media_error", "automatic_update_error"];

    public bool IsValid(DateTime utcNow, int retentionDays) =>
        Id != Guid.Empty && Consent && KnownCode(Code) &&
        Version is { Length: > 0 and <= 24 } && System.Version.TryParse(Version, out _) &&
        DateOnly.TryParseExact(Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
        day >= DateOnly.FromDateTime(utcNow.AddDays(-Math.Min(retentionDays, MaxPendingDays))) &&
        day <= DateOnly.FromDateTime(utcNow);
}
