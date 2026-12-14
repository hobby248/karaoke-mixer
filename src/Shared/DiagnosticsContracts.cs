namespace KaraokeMixer.Diagnostics;

public sealed record EnvironmentProfile(int Format, string OsName, string OsVersion, string OsBuild,
    string OsArchitecture, string ProcessArchitecture, string? CpuModel, int? PhysicalCores,
    int LogicalProcessors, long? TotalMemoryBytes, string? WebView2Version, string AppVersion,
    string? OsRelease = null);

public sealed record DiagnosticDevice(string? Name, int? SampleRate, int? BitsPerSample,
    int? Channels, string? DriverVersion);

public sealed record AudioDiagnosticSnapshot(string Source, bool CompatibilityMode, int Key,
    double MicGain, double MusicGain, double MusicMonitorGain, double MasterGain, double Echo,
    bool MicMuted, bool MusicMuted, bool MonitorMic, bool Recording,
    DiagnosticDevice? Microphone, DiagnosticDevice? Output, DiagnosticDevice? Monitor,
    long? BrowserUnderruns, long? BrowserOverruns, long? MicrophoneUnderruns,
    long? MicrophoneOverruns, long? MonitorUnderruns, long? MonitorOverruns,
    string[] RecentErrorCodes, int MixSampleRate = 48000, int MixBitsPerSample = 32,
    int MixChannels = 2, int OutputLatencyMilliseconds = 40,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] double MicBoostDb = 0);

public sealed record DiagnosticSnapshot(int Format, EnvironmentProfile Environment,
    DateTimeOffset CapturedAt, long? AvailableMemoryBytes, long? ProcessWorkingSetBytes,
    double? ProcessCpuPercent, AudioDiagnosticSnapshot? Audio, string DiscordSubsystem,
    string DiscordNoiseSuppression, string DiscordAutoGain, string VbCableLossNotes);

public sealed record EnvironmentUpload(Guid Id, bool Consent, EnvironmentProfile Profile);
public sealed record DiagnosticUpload(Guid Id, bool Consent, DiagnosticSnapshot Snapshot);

public sealed record EnvironmentHistoryItem(Guid Id, DateTimeOffset CapturedAt,
    DateTimeOffset LastSeenAt, EnvironmentProfile Profile);
public sealed record StoredDiagnostic(Guid Id, Guid TicketId, DateTimeOffset ReceivedAt,
    DiagnosticSnapshot Snapshot);
