using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using StreamStudio.Core.Processes;

namespace StreamStudio.Core.Obs;

/// <summary>Windows implementation of <see cref="IObsProcessHost"/>: processes by full path, OBS's windows and its tray icon.</summary>
internal sealed partial class Win32ObsProcessHost : IObsProcessHost
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint StillActive = 259;
    private const uint GwOwner = 4;
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    // Qt's QSystemTrayIcon: its hidden message window gets WM_APP+101 with NIN_SELECT (a left click) in the low word.
    private const uint QtTrayMessage = 0x8000 + 101;
    private const nint NinSelect = 0x0400;
    private const string QtTrayWindowTitle = "QTrayIconMessageWindow";

    public string ProgramFilesFolder => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    public string AppDataFolder => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public string? ReadRegistryInstallFolder()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = hive.OpenSubKey(@"SOFTWARE\OBS Studio");
            if (key?.GetValue(string.Empty) is string folder && folder.Trim().Length > 0) return folder.Trim();
        }

        return null;
    }

    public bool FileExists(string path) => File.Exists(path);

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public IReadOnlyList<int> FindProcesses(string exePath)
    {
        var result = new List<int>();
        var name = Path.GetFileNameWithoutExtension(exePath);
        var full = Path.GetFullPath(exePath);
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (ImagePath(process.Id) is { } image && string.Equals(Path.GetFullPath(image), full, StringComparison.OrdinalIgnoreCase)) result.Add(process.Id);
            }
        }

        return result;
    }

    public int Start(string exePath, string workingDirectory, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(exePath) { WorkingDirectory = workingDirectory, UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("OBS didn't start.");
        return process.Id;
    }

    public bool IsRunning(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (handle == 0) return false;
        try
        {
            return GetExitCodeProcess(handle, out var code) && code == StillActive;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public ProcessIdentity? Identify(int processId) => Win32ProcessInspector.Instance.Identify(processId);

    public ObsWindow? FindMainWindow(int processId)
    {
        ObsWindow? best = null;
        foreach (var handle in TopLevelWindows())
        {
            GetWindowThreadProcessId(handle, out var pid);
            if (pid != processId || GetWindow(handle, GwOwner) != 0) continue;
            var title = WindowTitle(handle);
            if (!title.StartsWith("OBS ", StringComparison.Ordinal)) continue;
            var window = new ObsWindow(handle, processId, title, IsWindowVisible(handle), IsIconic(handle));
            if (best is null || (window.Visible && !best.Visible)) best = window;
        }

        return best;
    }

    public bool BringToFront(ObsWindow window)
    {
        AllowSetForegroundWindow((uint)window.ProcessId);
        ShowWindow(window.Handle, IsIconic(window.Handle) ? SwRestore : SwShow);
        return SetForegroundWindow(window.Handle) || IsWindowVisible(window.Handle);
    }

    public bool ClickTrayIcon(int processId)
    {
        foreach (var handle in TopLevelWindows())
        {
            GetWindowThreadProcessId(handle, out var pid);
            if (pid != processId || WindowTitle(handle) != QtTrayWindowTitle) continue;
            AllowSetForegroundWindow((uint)processId);
            return PostMessageW(handle, QtTrayMessage, 0, NinSelect);
        }

        return false;
    }

    public bool RequestClose(ObsWindow window) => PostMessageW(window.Handle, WmClose, 0, 0);

    public ObsWindow? FindBlockingWindow(ObsWindow mainWindow)
    {
        // While a dialog waits for an answer, Qt disables the app's other windows (WS_DISABLED) and drops their close requests.
        if (!IsWindow(mainWindow.Handle) || IsWindowEnabled(mainWindow.Handle)) return null;

        ObsWindow? other = null;
        foreach (var handle in TopLevelWindows())
        {
            // Windows come top first, so the first one found is the dialog on top (a message shown from Settings, say).
            if (handle == mainWindow.Handle || !IsWindowVisible(handle) || !IsWindowEnabled(handle)) continue;
            GetWindowThreadProcessId(handle, out var pid);
            if (pid != mainWindow.ProcessId || (GetWindowLongW(handle, GwlExStyle) & WsExToolWindow) != 0) continue;
            var window = new ObsWindow(handle, mainWindow.ProcessId, WindowTitle(handle), true, IsIconic(handle));
            if (IsOwnedBy(handle, mainWindow.Handle)) return window;
            other ??= window;
        }

        return other ?? mainWindow;
    }

    private static bool IsOwnedBy(nint window, nint owner)
    {
        var current = GetWindow(window, GwOwner);
        for (var depth = 0; current != 0 && depth < 8; depth++)
        {
            if (current == owner) return true;
            current = GetWindow(current, GwOwner);
        }

        return false;
    }

    private static unsafe string? ImagePath(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (handle == 0) return null;
        try
        {
            var buffer = stackalloc char[1024];
            uint size = 1024;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static unsafe string WindowTitle(nint handle)
    {
        var buffer = stackalloc char[512];
        var length = GetWindowTextW(handle, buffer, 512);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    private static unsafe List<nint> TopLevelWindows()
    {
        var list = new List<nint>();
        var gc = GCHandle.Alloc(list);
        try
        {
            EnumWindows(&Collect, GCHandle.ToIntPtr(gc));
        }
        finally
        {
            gc.Free();
        }

        return list;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint handle, nint state)
    {
        ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(handle);
        return 1;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(nint process, uint flags, char* buffer, ref uint size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint window, char* buffer, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowEnabled(nint window);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowLongW(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
