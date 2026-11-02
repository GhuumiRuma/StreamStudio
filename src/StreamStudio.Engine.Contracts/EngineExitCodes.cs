namespace StreamStudio.Engine.Contracts;

/// <summary>Exit codes of StreamStudio.Engine.exe, so the app can explain what went wrong in plain words.</summary>
public static class EngineExitCodes
{
    public const int Ok = 0;
    public const int BadArguments = 10;
    public const int LibobsLoadFailed = 11;
    public const int VersionMismatch = 12;
    public const int VisualCppRuntimeTooOld = 13;
    public const int StartupFailed = 14;
    public const int VideoResetFailed = 15;
    public const int AudioResetFailed = 16;
    public const int IpcFailed = 20;
    public const int Crashed = 30;

    /// <summary>A short, friendly explanation for the owner.</summary>
    public static string Describe(int exitCode) => exitCode switch
    {
        Ok => "The video engine stopped normally.",
        BadArguments => "The video engine was started the wrong way. Restarting Stream Studio should fix it.",
        LibobsLoadFailed => "The video engine files are missing or damaged. Open Setup and download the video engine again.",
        VersionMismatch => "The video engine files are the wrong version. Open Setup and download the video engine again.",
        VisualCppRuntimeTooOld => "Windows needs the latest Microsoft Visual C++ runtime for the video engine. Install it from https://aka.ms/vs/17/release/vc_redist.x64.exe and try again.",
        StartupFailed => "The video engine couldn't start. Restarting Stream Studio or your PC usually fixes this.",
        VideoResetFailed => "The video engine couldn't use your graphics card. Updating your graphics driver usually fixes this.",
        AudioResetFailed => "The video engine couldn't start its audio. Check that Windows audio is working and try again.",
        IpcFailed => "The video engine lost contact with Stream Studio.",
        Crashed => "The video engine crashed.",
        _ => $"The video engine stopped unexpectedly (code {exitCode}).",
    };
}
