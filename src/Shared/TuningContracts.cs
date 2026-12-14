using System;
using System.Text.Json;

namespace KaraokeMixer.Shared;

[Flags]
public enum TuningPermissions { None = 0, Microphone = 1, Music = 2, Mix = 4, All = 7 }

public sealed record TuningState
{
    public long Revision { get; init; }
    public double MicGain { get; init; } = 100;
    public double MicBoostDb { get; init; }
    public double MicGateThresholdDb { get; init; } = -45;
    public double MicInputDb { get; init; } = -100;
    public double MusicGain { get; init; } = 70;
    public double MusicMonitorGain { get; init; } = 56;
    public double MasterGain { get; init; } = 80;
    public double Echo { get; init; }
    public bool MicGateEnabled { get; init; }
    public bool MicGateOpen { get; init; }
    public bool MicMute { get; init; }
    public bool MusicMute { get; init; }
    public bool MonitorMic { get; init; }
    public bool CanMonitor { get; init; }
    public bool CanMusicMonitor { get; init; }
    public bool CanChangeKey { get; init; }
    public bool Busy { get; init; }
    public bool Running { get; init; }
    public int Key { get; init; }
}

public sealed record TuningCommand(Guid Id, long ExpectedRevision, string Action, JsonElement Value);
public sealed record CreateTuning(Guid Id, TuningState State, TuningPermissions Permissions, bool Consent = false);
public sealed record TuningInvitation(Guid SessionId, string Code, DateTimeOffset CodeExpires, DateTimeOffset Expires);
public sealed record JoinTuning(string Code, bool Consent = false);
public sealed record ApproveTuning(bool Allow);
public sealed record OwnerTuningPoll(TuningState State, Guid? CompletedCommandId = null, bool Applied = false);
public sealed record TuningCommandDelivery(TuningCommand Command, DateTimeOffset Expires);
public sealed record OwnerTuningView(string Status, bool Pending, TuningCommandDelivery? Delivery);
public sealed record HelperTuningView(string Status, TuningState? State, TuningPermissions Permissions, Guid? LastCommandId = null, string? LastCommandStatus = null);

public static class TuningRules
{
    public static bool ValidState(TuningState state) => state is not null && state.Revision >= 0 &&
        Range(state.MicGain, 0, 150) && Range(state.MicBoostDb, 0, 20) &&
        Range(state.MicGateThresholdDb, -80, -10) && Range(state.MicInputDb, -100, 12) &&
        Range(state.MusicGain, 0, 150) && Range(state.MusicMonitorGain, 0, 150) &&
        Range(state.MasterGain, 0, 100) && Range(state.Echo, 0, 40) && state.Key is >= -12 and <= 12;

    public static TuningPermissions Permission(string action) => action switch
    {
        "micGain" or "micBoostDb" or "micGateThresholdDb" or "micGateEnabled" or "micMute" => TuningPermissions.Microphone,
        "musicGain" or "musicMonitorGain" or "key" or "musicMute" => TuningPermissions.Music,
        "masterGain" or "echo" or "monitorMic" => TuningPermissions.Mix,
        _ => TuningPermissions.None
    };

    public static bool ValidCommand(TuningCommand command)
    {
        if (command is null || command.Id == Guid.Empty || command.ExpectedRevision < 0 || command.Value.ValueKind is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) || command.Value.GetRawText().Length > 64) return false;
        return command.Action switch
        {
            "micGain" or "musicGain" or "musicMonitorGain" => Number(command.Value, 0, 150),
            "micBoostDb" => Number(command.Value, 0, 20),
            "micGateThresholdDb" => Number(command.Value, -80, -10),
            "masterGain" => Number(command.Value, 0, 100),
            "echo" => Number(command.Value, 0, 40),
            "key" => command.Value.ValueKind == JsonValueKind.Number && command.Value.TryGetInt32(out int key) && key is >= -12 and <= 12,
            "micGateEnabled" or "micMute" or "musicMute" or "monitorMic" => command.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            _ => false
        };
    }

    private static bool Range(double value, double min, double max) => double.IsFinite(value) && value >= min && value <= max;
    private static bool Number(JsonElement value, double min, double max) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && Range(number, min, max);
}
