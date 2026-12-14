namespace KaraokeMixer.Shared;

public sealed record ChoirTrack(string Fingerprint, int DurationMs);
public sealed record ChoirAdmission(ChoirTrack Track, bool Consent, string? Code);
public sealed record ChoirCommand(string Action, int PositionMs = 0);
public sealed record ChoirCue(long Revision, long AtMs, int PositionMs, bool Playing)
{
    public int PositionAt(double serverMs, int durationMs) =>
        (int)Math.Clamp(PositionMs + (Playing ? Math.Max(0, serverMs - AtMs) : 0), 0, durationMs);
}
public sealed record ChoirView(Guid RoomId, string? Code, bool Host, bool GuestPresent, bool HostReady, bool GuestReady,
    long ServerMs, int DurationMs, ChoirCue Current, ChoirCue? Pending);

public static class ChoirRules
{
    public const int MaxDurationMs = 4 * 60 * 60 * 1000;
    public const int LeadMs = 3000;
    public static bool ValidTrack(ChoirTrack? track) => track is { Fingerprint.Length: 64, DurationMs: > 0 and <= MaxDurationMs }
        && track.Fingerprint.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    public static bool ValidCode(string? code) => code is { Length: 10 } && code.All(c => c is >= '0' and <= '9');
}
