namespace StreamStudio.Core.Settings;

public sealed class StreamRecordingSettings
{
    public const int DefaultCleanupAgeDays = 30;
    public const int MinCleanupAgeDays = 1;
    public const int MaxCleanupAgeDays = 3650;
    public const int DefaultMaxStorageGb = 100;
    public const int MinMaxStorageGb = 1;
    public const int MaxMaxStorageGb = 10000;

    public bool AutoRecord { get; set; } = true;
    public bool VoiceClips { get; set; }
    public bool AutoCleanup { get; set; }
    public int CleanupAgeDays { get; set; } = DefaultCleanupAgeDays;
    public int MaxStorageGb { get; set; } = DefaultMaxStorageGb;
}
